// XryExtract - eksport drzewa katalogow i plikow z kontenera .xry (MSAB XRY/XAMN)
// do zwyklego systemu plikow. Korzysta z bibliotek MSAB (XryCoreClr.dll + XryCore.dll)
// wyjetych z XAMN Viewer.exe - format .xry jest szyfrowany, wiec odczyt idzie przez rdzen MSAB.
//
// Uzycie: dotnet XryExtract.dll <plik.xry> <katalog_wyjsciowy> [--password HASLO] [--no-tree] [--hash-source] [--threads N | --procs N]
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Diagnostics;
using XryCoreClr;

class XryExtract
{
    const uint ID_VIEW = 0x00454956;   // "VIE"
    const uint ID_FOLDER = 0x004C4F46; // "FOL"
    const uint ID_FILE = 0x004C4946;   // "FIL"

    static XryIfcClr xry;
    static DataFmtMgrIfcClr fmt;
    static XryImageIfcClr img;
    static string outRoot;
    static bool writeTree = true;
    static StreamWriter manifest, tree, log;
    static HashSet<uint> exported = new HashSet<uint>();
    static HashSet<uint> visitedTree = new HashSet<uint>();
    static Dictionary<uint, string> propSid = new Dictionary<uint, string>();
    static Dictionary<uint, string> propName = new Dictionary<uint, string>();
    static int nFiles, nFolders, nErrors, nHashOk, nHashBad, nNoData, nAbx;
    static long nBytes;
    static readonly object logLock = new object();
    // pomiar czasu etapow (suma po watkach, w tickach Stopwatch)
    static long tMeta, tOpen, tRead, tHash, tWrite, tDirs;
    static readonly HashSet<string> knownDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // katalogi juz utworzone (watek glowny)
    static long Tick() { return Stopwatch.GetTimestamp(); }
    static double Sec(long t) { return (double)t / Stopwatch.Frequency; }

    // ---- tryb wielowatkowy: drzewo przechodzi watek glowny (nazwy/sciezki deterministyczne),
    // ---- odczyt danych + hashe + zapis robia watki robocze, kazdy z WLASNYM uchwytem do pliku .xry
    static int threads = 1;
    // ---- tryb wieloprocesowy (--procs N): jak wyzej, ale odczyt/hashe/zapis robi N OSOBNYCH procesow
    // ---- (biblioteka MSAB serializuje otwieranie strumieni w obrebie procesu, wiec watki sie blokuja)
    static int procs = 1;
    static bool Par { get { return threads > 1 || procs > 1; } }
    static string inputPath, inputPassword;
    static long seqNext;                                   // numer kolejny wiersza manifestu (watek glowny)
    static long seqWritten;                                // pierwszy jeszcze niezapisany wiersz
    static readonly Dictionary<long, string> pendingRows = new Dictionary<long, string>();
    static readonly HashSet<string> pendingPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // zarezerwowane, jeszcze niezapisane
    static readonly Queue<Job> queue = new Queue<Job>();
    static bool queueDone;
    const int QueueMax = 4096;

    class Job
    {
        public long Seq; public ulong ImgNo; public NODEID Id; public string Path, Rel;
        public bool HasData; public uint DataType;
        public string Md5x = "", Sha1x = "", FFormat = "", Deleted, XPath, Props;
    }

    static int Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--worker-proc") return ChildMain(args[1]);
        Console.OutputEncoding = Encoding.UTF8;
        string input = null, output = null, password = null; bool hashSource = false;
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (a == "--password" && i + 1 < args.Length) password = args[++i];
            else if (a == "--no-tree") writeTree = false;
            else if (a == "--hash-source") hashSource = true;
            else if (a == "--threads" && i + 1 < args.Length)
            {
                if (!int.TryParse(args[++i], out threads) || threads < 1 || threads > 256)
                { Console.Error.WriteLine("--threads: podaj liczbe 1..256"); return 2; }
            }
            else if (a == "--procs" && i + 1 < args.Length)
            {
                if (!int.TryParse(args[++i], out procs) || procs < 1 || procs > 64)
                { Console.Error.WriteLine("--procs: podaj liczbe 1..64"); return 2; }
            }
            else if (input == null) input = a;
            else if (output == null) output = a;
        }
        if (input == null || output == null)
        {
            Console.Error.WriteLine("Uzycie: XryExtract <plik.xry> <katalog_wyjsciowy> [--password HASLO] [--no-tree] [--hash-source] [--threads N | --procs N]");
            return 2;
        }
        if (threads > 1 && procs > 1) { Console.Error.WriteLine("Podaj --threads albo --procs, nie oba naraz."); return 2; }
        input = Path.GetFullPath(input);
        outRoot = Path.GetFullPath(output);
        if (!File.Exists(input)) { Console.Error.WriteLine("Brak pliku: " + input); return 2; }
        Directory.CreateDirectory(outRoot);

        var utf8bom = new UTF8Encoding(true);
        log = new StreamWriter(Path.Combine(outRoot, "_extract_log.txt"), false, utf8bom);
        Log("XryExtract start " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        Log("Zrodlo: " + input);
        var fi = new FileInfo(input);
        Log("Rozmiar zrodla: " + fi.Length + " B, LastWrite(UTC): " + fi.LastWriteTimeUtc.ToString("yyyy-MM-dd HH:mm:ss"));
        string srcHashBefore = null;
        if (hashSource) { srcHashBefore = Sha256File(input); Log("SHA-256 zrodla (przed): " + srcHashBefore); }
        inputPath = input; inputPassword = password;
        if (procs > 1) Log("Procesy eksportu: " + procs); else Log("Watki eksportu: " + threads);

        STATUS st = CoreManagerClr.RequestCoreModule(ref xry);
        if (xry == null) { Log("BLAD: nie udalo sie zaladowac XryCore (status " + Hex(st) + ")"); log.Close(); return 1; }
        xry.GetDataFmtMgr(ref fmt);

        XryFileIfcClr file = null;
        st = password == null ? xry.OpenXryFile(ref file, input) : xry.OpenXryFile(ref file, input, password);
        string msg = null; xry.GetStatusMessage(ref msg, st);
        Log("OpenXryFile: " + Hex(st) + " " + msg);
        if (file == null) { Log("BLAD: nie mozna otworzyc pliku .xry"); log.Close(); return 1; }

        manifest = new StreamWriter(Path.Combine(outRoot, "_manifest.csv"), false, utf8bom);
        manifest.WriteLine(string.Join(";", new[] { "image", "node_id", "relative_path", "size", "md5", "sha1", "sha256",
            "md5_xry", "sha1_xry", "hash_check", "deleted", "xry_path", "properties" }));
        if (writeTree) tree = new StreamWriter(Path.Combine(outRoot, "_tree.txt"), false, utf8bom);

        var workers = new List<Thread>();
        if (threads > 1)
        {
            for (int w = 0; w < threads; w++)
            {
                int wn = w;
                var th = new Thread(() => Worker(wn)) { IsBackground = true, Name = "xry-worker-" + w };
                th.Start(); workers.Add(th);
            }
        }
        if (procs > 1) { localFile = file; StartChildren(); }

        ulong nImg = file.GetImageCount();
        Log("Liczba obrazow (images): " + nImg + ", GUID pliku: " + file.GetGuid());
        for (ulong i = 0; i < nImg; i++)
        {
            img = file.GetImage(i);
            exported.Clear(); visitedTree.Clear();
            string imgDir = nImg == 1 ? outRoot : Path.Combine(outRoot, "image_" + i);
            Log("== Obraz " + i + ": wezlow " + img.GetNodeCount());
            var views = new List<NODEID>();
            img.GetViewsOrdered(views);

            // 1) pelne drzewo wezlow (raport tekstowy)
            if (tree != null)
            {
                Log("  zapis _tree.txt ...");
                tree.WriteLine("### image " + i);
                foreach (var v in views) DumpTree(v, 0);
            }
            // 2) eksport hierarchii folderow: korzenie to wezly FOL bezposrednio pod widokami (widok "Folders")
            Log("  eksport plikow ...");
            string filesDir = Path.Combine(imgDir, "files");
            foreach (var v in views)
                foreach (var c in Children(v))
                {
                    if (TypeOf(c) == ID_FOLDER) ExportNode(c, filesDir, i, "");
                }
            // 3) pliki (FIL) poza hierarchia folderow - np. tylko w widoku "Unrecognized" itp.
            foreach (var v in views)
            {
                string vname = NodeName(v);
                CollectOrphans(v, Path.Combine(imgDir, "_other_views", Sanitize(vname)), i, 0);
            }
        }

        if (threads > 1)
        {
            lock (queue) { queueDone = true; Monitor.PulseAll(queue); }
            foreach (var th in workers) th.Join();
            // zadania, ktorych nie przejal zaden watek (np. gdy zaden nie otworzyl pliku) - wykonaj w watku glownym
            int left = queue.Count;
            if (left > 0) Log("Wykonuje w watku glownym pozostale zadania: " + left);
            while (queue.Count > 0) { var j = queue.Dequeue(); RunJob(j, file.GetImage(j.ImgNo)); }
        }
        if (procs > 1) StopChildren(file);
        lock (pendingRows) if (pendingRows.Count > 0) Log("BLAD wewnetrzny: niezapisane wiersze manifestu: " + pendingRows.Count);
        manifest.Close();
        if (tree != null) tree.Close();
        xry.CloseXryFile(ref file);

        Log("Podsumowanie: folderow " + nFolders + ", plikow " + nFiles + " (" + nBytes + " B), bez danych " + nNoData +
            ", hash OK " + nHashOk + ", ABX zdekodowane (hash XRY = oryginal binarny) " + nAbx + ", hash NIEZGODNY " + nHashBad + ", bledow " + nErrors);
        Log(string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "Czas etapow [s, suma watkow/procesow]: metadane {0:F1}, katalogi/nazwy {5:F1}, otwarcie strumieni {1:F1}, odczyt danych {2:F1}, hashe {3:F1}, zapis na dysk {4:F1}",
            Sec(tMeta), Sec(tOpen), Sec(tRead), Sec(tHash), Sec(tWrite), Sec(tDirs)));
        if (hashSource)
        {
            string after = Sha256File(input);
            Log("SHA-256 zrodla (po):    " + after + (after == srcHashBefore ? "  [ZGODNY]" : "  [ROZNY!]"));
        }
        Log("Koniec " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        log.Close();
        return nErrors == 0 && nHashBad == 0 ? 0 : 3;
    }

    // ---------------------------------------------------------------- eksport
    static void ExportNode(NODEID id, string parentDir, ulong imgNo, string relParent)
    {
        uint t = TypeOf(id);
        string name = NodeName(id);
        if (t == ID_FOLDER)
        {
            string dir = UniquePath(parentDir, Sanitize(name), id, true);
            string rel = relParent + Path.GetFileName(dir) + "\\";
            if (exported.Add(id._Val))
            {
                EnsureDir(dir);
                nFolders++;
                Emit(seqNext++, Row(imgNo, id, "files\\" + rel, "", "", "", "", "", "", "folder", IsDeleted(id), XryPath(id), PropsString(id)));
            }
            foreach (var c in Children(id))
            {
                uint ct = TypeOf(c);
                if (ct == ID_FOLDER || ct == ID_FILE) ExportNode(c, dir, imgNo, rel);
            }
        }
        else if (t == ID_FILE)
        {
            if (!exported.Add(id._Val)) return;
            string path = UniquePath(parentDir, Sanitize(name), id, false);
            WriteFile(id, path, imgNo, "files\\" + relParent + Path.GetFileName(path));
            // pliki moga miec dzieci (np. zawartosc archiwow) - eksport do katalogu "<plik>.contents"
            var ch = Children(id);
            bool any = false;
            foreach (var c in ch) { uint ct = TypeOf(c); if (ct == ID_FOLDER || ct == ID_FILE) { any = true; break; } }
            if (any)
            {
                string sub = path + ".contents";
                if (IsTaken(sub)) sub = path + ".contents__node" + id._Val;
                EnsureDir(sub);
                foreach (var c in ch) ExportNode(c, sub, imgNo, relParent + Path.GetFileName(sub) + "\\");
            }
        }
    }

    static void CollectOrphans(NODEID id, string dir, ulong imgNo, int depth)
    {
        if (depth > 64) return;
        foreach (var c in Children(id))
        {
            if (TypeOf(c) == ID_FILE && !exported.Contains(c._Val))
            {
                // odtworz sciezke z wlasciwosci/sciezki wezla
                string xp = XryPath(c);
                exported.Add(c._Val);
                try
                {
                    long t0 = Tick();
                    string sub = dir;
                    EnsureDir(sub);
                    foreach (var part in xp.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        // czesc sciezki moze byc plikiem (np. zawartosc archiwum: ...\Document.tar\plik) -> katalog "<plik>.contents"
                        string next = Path.Combine(sub, Sanitize(part));
                        if (!knownDirs.Contains(next) && !Directory.Exists(LongPath(next)) && IsTaken(next))
                        {
                            next += ".contents";
                            if (!knownDirs.Contains(next) && !Directory.Exists(LongPath(next)) && IsTaken(next)) next += "__node" + c._Val;
                        }
                        EnsureDir(next);
                        sub = next;
                    }
                    string path = UniquePath(sub, Sanitize(NodeName(c)), c, false);
                    tDirs += Tick() - t0;
                    WriteFile(c, path, imgNo, Path.GetRelativePath(outRoot, path));
                }
                catch (Exception e)
                {
                    Interlocked.Increment(ref nErrors);
                    Log("BLAD przy wezle #" + c._Val + " (" + xp + "): " + e.Message);
                    Emit(seqNext++, Row(imgNo, c, "", "", "", "", "", "", "", "ERROR: " + e.Message, IsDeleted(c), xp, PropsString(c)));
                }
            }
            else CollectOrphans(c, dir, imgNo, depth + 1);
        }
    }

    // Watek glowny: zbiera metadane wezla (biblioteka formatow MSAB tylko tutaj), rezerwuje sciezke
    // i wykonuje zadanie od razu (1 watek) albo kolejkuje je dla watkow roboczych.
    static void WriteFile(NODEID id, string path, ulong imgNo, string rel)
    {
        var job = new Job { Seq = seqNext++, ImgNo = imgNo, Id = id, Path = path, Rel = rel };
        long t0 = Tick();
        try
        {
            // jeden przebieg po wlasciwosciach (dawniej osobno: hashe, deleted, lista wlasciwosci)
            var props = new List<XPROPID>();
            img.GetProperties(id, props);
            var sb = new StringBuilder();
            string deleted = null;
            foreach (var pid in props)
            {
                var p = img.GetProperty(pid); if (p == null) continue;
                var pt = p.GetType();
                string sid = Sid(pt);
                if (sid == "raw_data") { if (!job.HasData) { job.HasData = true; job.DataType = pt._Val; } continue; }
                string v = PropStr(p);
                if (sid == "md5") job.Md5x = v.Trim().ToLowerInvariant();
                else if (sid == "sha1") job.Sha1x = v.Trim().ToLowerInvariant();
                else if (sid == "file_format") job.FFormat = v.Trim();
                else if (sid == "deleted" && deleted == null) deleted = v;
                if (sid == "md5" || sid == "sha1" || sid == "internal_hash" || sid == "processed_by_module") continue;
                if (sb.Length > 0) sb.Append(" | ");
                sb.Append(PName(pt)).Append('=').Append(OneLine(v));
            }
            job.Deleted = deleted ?? ""; job.XPath = XryPath(id); job.Props = sb.ToString();
            tMeta += Tick() - t0;
        }
        catch (Exception e)
        {   // numer wiersza juz przydzielony - musi zostac zapisany, inaczej manifest stanie w miejscu
            Interlocked.Increment(ref nErrors);
            Log("BLAD przy " + rel + " (#" + id._Val + "): " + e.Message);
            Emit(job.Seq, Row(imgNo, id, rel, "", "", "", "", "", "", "ERROR: " + e.Message, "", "", ""));
            return;
        }
        if (procs > 1) { lock (pendingPaths) pendingPaths.Add(path); Dispatch(job); return; }
        if (threads <= 1 || workersFailed >= threads) { RunJob(job, img); return; }
        lock (pendingPaths) pendingPaths.Add(path);
        lock (queue)
        {
            while (queue.Count >= QueueMax && workersFailed < threads) Monitor.Wait(queue);
            queue.Enqueue(job); Monitor.PulseAll(queue);
        }
    }

    static void Worker(int wn)
    {
        XryFileIfcClr wf = null;
        var imgs = new Dictionary<ulong, XryImageIfcClr>();
        try
        {
            STATUS st = inputPassword == null ? xry.OpenXryFile(ref wf, inputPath) : xry.OpenXryFile(ref wf, inputPath, inputPassword);
            if (wf == null) throw new IOException("watek " + wn + ": OpenXryFile " + Hex(st));
        }
        catch (Exception e) { Log("BLAD: " + e.Message + " - watek konczy prace, zadania przejma pozostale"); wf = null; }
        if (wf == null) { lock (queue) { workersFailed++; Monitor.PulseAll(queue); } return; }
        var buf = new byte[1 << 20];
        while (true)
        {
            Job job;
            lock (queue)
            {
                while (queue.Count == 0 && !queueDone) Monitor.Wait(queue);
                if (queue.Count == 0) break;
                job = queue.Dequeue(); Monitor.PulseAll(queue);
            }
            XryImageIfcClr wi;
            try { if (!imgs.TryGetValue(job.ImgNo, out wi)) imgs[job.ImgNo] = wi = wf.GetImage(job.ImgNo); }
            catch (Exception e) { wi = null; Log("BLAD watek " + wn + ": GetImage " + e.Message); }
            RunJob(job, wi, buf);
        }
        xry.CloseXryFile(ref wf);
    }
    static int workersFailed;

    // Wynik przeniesienia jednego pliku (liczony w watku/procesie roboczym albo w watku glownym)
    class Res
    {
        public long Size; public string Md5 = "", Sha1 = "", Sha256 = "", Err;
        public bool HadData; public long TOpen, TRead, THash, TWrite;
    }

    static void RunJob(Job job, XryImageIfcClr im, byte[] buf = null)
    {
        if (!Par) { try { EnsureDir(Path.GetDirectoryName(job.Path)); } catch (Exception e) { Finish(job, new Res { Err = e.Message }); return; } }
        Finish(job, Transfer(im, job.Id, job.HasData, job.DataType, job.Path, buf));
    }

    // Odczyt raw_data strumieniem, hashe MD5/SHA1/SHA256, zapis pliku.
    // Uzywa tylko podanego obrazu (uchwytu) - bez biblioteki formatow, wiec moze dzialac w watku/procesie roboczym.
    static Res Transfer(XryImageIfcClr im, NODEID id, bool hasData, uint dataType, string path, byte[] buf)
    {
        var r = new Res();
        try
        {
            if (im == null) throw new IOException("brak uchwytu obrazu");
            XryPropertyIfcClr data = null;
            long t0 = Tick(), tr = 0, th = 0, tw = 0, t1;
            if (hasData)
            {
                var props = new List<XPROPID>();
                im.GetProperties(id, props);
                foreach (var pid in props)
                {
                    var p = im.GetProperty(pid);
                    if (p != null && p.GetType()._Val == dataType) { data = p; break; }
                }
                if (data == null) throw new IOException("brak wlasciwosci raw_data w uchwycie odczytu");
            }
            t1 = Tick();
            var fs0 = new FileStream(LongPath(path), FileMode.CreateNew, FileAccess.Write); tw += Tick() - t1;
            using (var fs = fs0)
            using (var hMd5 = MD5.Create()) using (var hSha1 = SHA1.Create()) using (var hSha256 = SHA256.Create())
            {
                if (data != null)
                {
                    IStreamWrapper s = null;
                    STATUS st = im.CreatePropStream(data, ref s);
                    if (s == null) throw new IOException("CreatePropStream: " + Hex(st));
                    r.TOpen = Tick() - t0;
                    if (buf == null) buf = new byte[1 << 20];
                    int n;
                    while (true)
                    {
                        t1 = Tick(); n = s.Read(buf, 0, buf.Length); tr += Tick() - t1;
                        if (n <= 0) break;
                        t1 = Tick(); fs.Write(buf, 0, n); tw += Tick() - t1;
                        t1 = Tick(); hMd5.TransformBlock(buf, 0, n, null, 0); hSha1.TransformBlock(buf, 0, n, null, 0); hSha256.TransformBlock(buf, 0, n, null, 0); th += Tick() - t1;
                        r.Size += n;
                    }
                    s.Close();
                }
                var empty = new byte[0];
                hMd5.TransformFinalBlock(empty, 0, 0); hSha1.TransformFinalBlock(empty, 0, 0); hSha256.TransformFinalBlock(empty, 0, 0);
                r.Md5 = ToHex(hMd5.Hash); r.Sha1 = ToHex(hSha1.Hash); r.Sha256 = ToHex(hSha256.Hash);
                t1 = Tick();
            }
            tw += Tick() - t1; // zamkniecie pliku
            r.TRead = tr; r.THash = th; r.TWrite = tw; r.HadData = data != null;
        }
        catch (Exception e) { r.Err = e.Message; r.Md5 = r.Sha1 = r.Sha256 = ""; }
        return r;
    }

    // Porownanie z hashem XRY, liczniki, wiersz manifestu. Bezpieczne wielowatkowo.
    static void Finish(Job job, Res r)
    {
        string check;
        if (r.Err == null)
        {
            Interlocked.Add(ref tOpen, r.TOpen); Interlocked.Add(ref tRead, r.TRead); Interlocked.Add(ref tHash, r.THash); Interlocked.Add(ref tWrite, r.TWrite);
            if (!r.HadData) { check = "no_data"; Interlocked.Increment(ref nNoData); }
            else if (job.Md5x == "" && job.Sha1x == "") check = "no_reference";
            else if ((job.Md5x == "" || job.Md5x == r.Md5) && (job.Sha1x == "" || job.Sha1x == r.Sha1)) { check = "OK"; Interlocked.Increment(ref nHashOk); }
            else if (job.FFormat.Equals("ABX", StringComparison.OrdinalIgnoreCase))
            {   // Android Binary XML: XRY przechowuje wersje zdekodowana do tekstu, hash XRY dotyczy oryginalu binarnego
                check = "ABX_DECODED"; Interlocked.Increment(ref nAbx);
            }
            else { check = "MISMATCH"; Interlocked.Increment(ref nHashBad); Log("UWAGA: niezgodny hash " + job.Rel); }
            long tot = Interlocked.Add(ref nBytes, r.Size);
            int nf = Interlocked.Increment(ref nFiles);
            if (nf % 2000 == 0) Log("  ... plikow " + nf + ", " + (tot >> 20) + " MB, " + DateTime.Now.ToString("HH:mm:ss"));
        }
        else
        {
            check = "ERROR: " + r.Err; Interlocked.Increment(ref nErrors);
            Log("BLAD przy " + job.Rel + " (#" + job.Id._Val + "): " + r.Err);
        }
        if (Par) lock (pendingPaths) pendingPaths.Remove(job.Path);
        Emit(job.Seq, Row(job.ImgNo, job.Id, job.Rel, r.Size.ToString(), r.Md5, r.Sha1, r.Sha256, job.Md5x, job.Sha1x, check, job.Deleted, job.XPath, job.Props));
    }

    // ---------------------------------------------------------------- procesy robocze (--procs N)
    // Protokol (stdin/stdout procesu potomnego, UTF-8, jedna linia = jeden komunikat, sciezki/teksty w Base64):
    //   rodzic -> potomny:  pierwsza linia "N" albo "P<haslo b64>", dalej  J \t seq \t obraz \t wezel \t typ_danych|-1 \t sciezka
    //   potomny -> rodzic:  READY  |  F \t blad  |  R \t seq \t rozmiar \t md5 \t sha1 \t sha256 \t mial_dane \t tOpen \t tRead \t tHash \t tWrite \t blad
    class Child
    {
        public int No; public Process P; public StreamWriter In; public Thread Reader;
        public bool Dead; public readonly Dictionary<long, Job> InFlight = new Dictionary<long, Job>();
    }
    static readonly List<Child> children = new List<Child>();
    static readonly object childLock = new object();
    static readonly List<Job> retryJobs = new List<Job>();   // zadania procesow, ktore padly - wykona watek glowny
    const int PerChildMax = 8;
    static string B64(string s) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(s ?? "")); }
    static string UnB64(string s) { return Encoding.UTF8.GetString(Convert.FromBase64String(s)); }

    static void StartChildren()
    {
        string exe = Environment.ProcessPath;
        string dll = typeof(XryExtract).Assembly.Location;
        bool viaDotnet = Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase);
        for (int n = 0; n < procs; n++)
        {
            var c = new Child { No = n };
            try
            {
                var psi = new ProcessStartInfo(exe, (viaDotnet ? "\"" + dll + "\" " : "") + "--worker-proc \"" + inputPath + "\"")
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false)
                };
                c.P = Process.Start(psi);
                int no = n;
                c.P.ErrorDataReceived += (s, e) => { if (!string.IsNullOrEmpty(e.Data)) Log("  [proces " + no + "] " + e.Data); };
                c.P.BeginErrorReadLine();
                c.In = c.P.StandardInput;
                c.In.WriteLine(inputPassword == null ? "N" : "P" + B64(inputPassword)); c.In.Flush();
                c.Reader = new Thread(() => ChildReader(c)) { IsBackground = true, Name = "xry-proc-" + n };
                c.Reader.Start();
            }
            catch (Exception e) { Log("BLAD: nie mozna uruchomic procesu roboczego " + n + ": " + e.Message); c.Dead = true; }
            children.Add(c);
        }
    }

    static void ChildReader(Child c)
    {
        try
        {
            string line;
            var stdout = c.P.StandardOutput;
            while ((line = stdout.ReadLine()) != null)
            {
                if (line.StartsWith("R\t"))
                {
                    var f = line.Split('\t');
                    long seq = long.Parse(f[1]);
                    Job job;
                    lock (childLock) { if (!c.InFlight.Remove(seq, out job)) continue; Monitor.PulseAll(childLock); }
                    var r = new Res
                    {
                        Size = long.Parse(f[2]), Md5 = f[3], Sha1 = f[4], Sha256 = f[5], HadData = f[6] == "1",
                        TOpen = long.Parse(f[7]), TRead = long.Parse(f[8]), THash = long.Parse(f[9]), TWrite = long.Parse(f[10]),
                        Err = f[11].Length == 0 ? null : UnB64(f[11])
                    };
                    Finish(job, r);
                }
                else if (line == "READY") { }
                else if (line.StartsWith("F\t")) Log("BLAD: proces roboczy " + c.No + ": " + UnB64(line.Substring(2)));
                else if (line.Length > 0) Log("  [proces " + c.No + "] " + line);
            }
        }
        catch (Exception e) { Log("BLAD: odczyt z procesu roboczego " + c.No + ": " + e.Message); }
        KillChild(c, "proces roboczy " + c.No + " zakonczyl prace");
    }

    // Oznacza proces jako niedzialajacy; jego niedokonczone zadania przejmuje watek glowny.
    static void KillChild(Child c, string why)
    {
        lock (childLock)
        {
            if (c.InFlight.Count > 0)
            {
                Log("BLAD: " + why + " - niedokonczone zadania (" + c.InFlight.Count + ") wykona proces glowny");
                retryJobs.AddRange(c.InFlight.Values); c.InFlight.Clear();
            }
            c.Dead = true;
            Monitor.PulseAll(childLock);
        }
        try { if (c.P != null && !c.P.HasExited) { c.In.Close(); } } catch { }
    }

    static void Dispatch(Job job)
    {
        string line = "J\t" + job.Seq + "\t" + job.ImgNo + "\t" + job.Id._Val + "\t" + (job.HasData ? job.DataType.ToString() : "-1") + "\t" + B64(job.Path);
        while (true)
        {
            RunRetries();
            Child best = null;
            lock (childLock)
            {
                if (retryJobs.Count > 0) continue;
                foreach (var c in children)
                    if (!c.Dead && (best == null || c.InFlight.Count < best.InFlight.Count)) best = c;
                if (best == null) break;   // zaden proces nie dziala - wykonaj lokalnie
                if (best.InFlight.Count >= PerChildMax) { Monitor.Wait(childLock, 1000); continue; }
                best.InFlight[job.Seq] = job;
            }
            try { best.In.WriteLine(line); best.In.Flush(); }
            catch (Exception e) { KillChild(best, "zapis do procesu roboczego " + best.No + ": " + e.Message); RunRetries(); }
            return;
        }
        RunLocal(job);
    }

    static void RunRetries()
    {
        List<Job> list;
        lock (childLock) { if (retryJobs.Count == 0) return; list = new List<Job>(retryJobs); retryJobs.Clear(); }
        foreach (var j in list) RunLocal(j);
    }

    static XryFileIfcClr localFile;   // uchwyt pliku glownego (do zadan przejetych po procesach)
    static void RunLocal(Job job)
    {
        try { if (File.Exists(LongPath(job.Path))) File.Delete(LongPath(job.Path)); } catch { }   // ew. czesciowy zapis padnietego procesu
        XryImageIfcClr im = null;
        try { im = localFile.GetImage(job.ImgNo); } catch { }
        RunJob(job, im);
    }

    static void StopChildren(XryFileIfcClr file)
    {
        foreach (var c in children) try { if (c.In != null) c.In.Close(); } catch { }
        foreach (var c in children)
        {
            if (c.Reader != null) c.Reader.Join();
            if (c.P != null) { c.P.WaitForExit(); if (c.P.ExitCode != 0) Log("UWAGA: proces roboczy " + c.No + " kod wyjscia " + c.P.ExitCode); }
        }
        RunRetries();
    }

    // Tryb procesu roboczego: wlasny rdzen XRY i wlasny uchwyt pliku .xry; tylko odczyt danych, hashe i zapis.
    static int ChildMain(string input)
    {
        var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
        try
        {
            string pw = stdin.ReadLine();
            if (pw == null) return 1;
            string password = pw.StartsWith("P") ? UnB64(pw.Substring(1)) : null;
            STATUS st = CoreManagerClr.RequestCoreModule(ref xry);
            if (xry == null) throw new IOException("nie udalo sie zaladowac XryCore (status " + Hex(st) + ")");
            XryFileIfcClr wf = null;
            st = password == null ? xry.OpenXryFile(ref wf, input) : xry.OpenXryFile(ref wf, input, password);
            if (wf == null) throw new IOException("OpenXryFile " + Hex(st));
            stdout.WriteLine("READY"); stdout.Flush();
            var imgs = new Dictionary<ulong, XryImageIfcClr>();
            var buf = new byte[1 << 20];
            string line;
            while ((line = stdin.ReadLine()) != null)
            {
                if (!line.StartsWith("J\t")) continue;
                var f = line.Split('\t');
                ulong imgNo = ulong.Parse(f[2]);
                long dt = long.Parse(f[4]);
                Res r;
                XryImageIfcClr wi = null;
                try { if (!imgs.TryGetValue(imgNo, out wi)) imgs[imgNo] = wi = wf.GetImage(imgNo); } catch { wi = null; }
                r = Transfer(wi, new NODEID(uint.Parse(f[3])), dt >= 0, dt >= 0 ? (uint)dt : 0, UnB64(f[5]), buf);
                stdout.WriteLine("R\t" + f[1] + "\t" + r.Size + "\t" + r.Md5 + "\t" + r.Sha1 + "\t" + r.Sha256 + "\t" + (r.HadData ? "1" : "0") +
                    "\t" + r.TOpen + "\t" + r.TRead + "\t" + r.THash + "\t" + r.TWrite + "\t" + (r.Err == null ? "" : B64(r.Err)));
                stdout.Flush();
            }
            xry.CloseXryFile(ref wf);
            return 0;
        }
        catch (Exception e)
        {
            try { stdout.WriteLine("F\t" + B64(e.Message)); stdout.Flush(); } catch { }
            return 1;
        }
    }

    // Wiersze manifestu zapisywane w kolejnosci przejscia drzewa, niezaleznie od kolejnosci konczenia zadan.
    static void Emit(long seq, string row)
    {
        lock (pendingRows)
        {
            if (seq != seqWritten) { pendingRows[seq] = row; return; }
            manifest.WriteLine(row); seqWritten++;
            string r;
            while (pendingRows.TryGetValue(seqWritten, out r)) { pendingRows.Remove(seqWritten); manifest.WriteLine(r); seqWritten++; }
        }
    }

    // ---------------------------------------------------------------- drzewo
    static void DumpTree(NODEID id, int depth)
    {
        string ind = new string(' ', depth * 2);
        if (!visitedTree.Add(id._Val)) { tree.WriteLine(ind + "#" + id._Val + " (powtorzenie)"); return; }
        string tn = null; fmt.GetNodeTypeName(img.GetNode(id).GetType(), ref tn);
        tree.WriteLine(ind + "#" + id._Val + " [" + tn + "] " + NodeName(id));
        var props = new List<XPROPID>(); img.GetProperties(id, props);
        foreach (var pid in props)
        {
            var p = img.GetProperty(pid); if (p == null) continue;
            if (Sid(p.GetType()) == "raw_data") { tree.WriteLine(ind + "    - " + PName(p.GetType()) + " = <dane binarne>"); continue; }
            tree.WriteLine(ind + "    - " + PName(p.GetType()) + " = " + OneLine(PropStr(p)));
        }
        if (depth < 64) foreach (var c in Children(id)) DumpTree(c, depth + 1);
    }

    // ---------------------------------------------------------------- pomocnicze
    static List<NODEID> Children(NODEID id)
    {
        var ch = new List<NODEID>();
        img.GetChildViewsOrdered(id, ch);
        var ch2 = new List<NODEID>();
        img.GetChildren_deprecated(id, ch2);
        if (ch2.Count == 0) return ch;
        var seen = new HashSet<uint>();
        foreach (var x in ch) seen.Add(x._Val);
        foreach (var x in ch2) if (seen.Add(x._Val)) ch.Add(x);
        return ch;
    }
    static uint TypeOf(NODEID id) { var n = img.GetNode(id); return n == null ? 0 : (uint)n.GetType(); }
    static string NodeName(NODEID id)
    {
        // preferuj wlasciwosc file_name, potem nazwe przyjazna rdzenia
        var props = new List<XPROPID>(); img.GetProperties(id, props);
        foreach (var pid in props)
        {
            var p = img.GetProperty(pid);
            if (p != null && Sid(p.GetType()) == "file_name") { string s = PropStr(p); if (!string.IsNullOrEmpty(s)) return s; }
        }
        string fn = null; fmt.GetNodeFriendlyName(img, id, ref fn);
        return string.IsNullOrEmpty(fn) ? ("node_" + id._Val) : fn;
    }
    static string XryPath(NODEID id) { string p = null; img.GetNodeFilePath(id, ref p); return p ?? ""; }
    static string IsDeleted(NODEID id)
    {
        var props = new List<XPROPID>(); img.GetProperties(id, props);
        foreach (var pid in props)
        {
            var p = img.GetProperty(pid);
            if (p != null && Sid(p.GetType()) == "deleted") return PropStr(p);
        }
        return "";
    }
    static string PropsString(NODEID id)
    {
        var sb = new StringBuilder();
        var props = new List<XPROPID>(); img.GetProperties(id, props);
        foreach (var pid in props)
        {
            var p = img.GetProperty(pid); if (p == null) continue;
            string sid = Sid(p.GetType());
            if (sid == "raw_data" || sid == "md5" || sid == "sha1" || sid == "internal_hash" || sid == "processed_by_module") continue;
            if (sb.Length > 0) sb.Append(" | ");
            sb.Append(PName(p.GetType())).Append('=').Append(OneLine(PropStr(p)));
        }
        return sb.ToString();
    }
    static string Sid(XPROPTYPE t)
    {
        string s;
        if (!propSid.TryGetValue(t._Val, out s)) { s = null; fmt.GetPropTypeStringId(t, ref s); propSid[t._Val] = s = s ?? ""; }
        return s;
    }
    static string PName(XPROPTYPE t)
    {
        string s;
        if (!propName.TryGetValue(t._Val, out s)) { s = null; fmt.GetPropName(img, t, ref s); propName[t._Val] = s = s ?? Sid(t); }
        return s;
    }
    static string PropStr(XryPropertyIfcClr p) { string v = null; try { fmt.GetPropString(img, p, ref v); } catch { } return v ?? ""; }
    static string OneLine(string s)
    {
        if (s == null) return "";
        s = s.Replace("\r", " ").Replace("\n", " ").Replace("\t", " ");
        return s.Length > 2000 ? s.Substring(0, 2000) + "..." : s;
    }
    static string Row(ulong img, NODEID id, params string[] cols)
    {
        var all = new List<string>(); all.Add(img.ToString()); all.Add(id._Val.ToString()); all.AddRange(cols);
        for (int i = 0; i < all.Count; i++)
        {
            string c = all[i] ?? "";
            if (c.IndexOfAny(new[] { ';', '"', '\n', '\r' }) >= 0) c = "\"" + c.Replace("\"", "\"\"") + "\"";
            all[i] = c;
        }
        return string.Join(";", all);
    }
    static readonly string[] Reserved = { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };
    static string Sanitize(string n)
    {
        if (string.IsNullOrEmpty(n)) return "_";
        var sb = new StringBuilder(n.Length);
        foreach (char ch in n) sb.Append(ch < 32 || "<>:\"/\\|?*".IndexOf(ch) >= 0 ? '_' : ch);
        string s = sb.ToString().TrimEnd(' ', '.');
        if (s.Length == 0 || s == "." || s == "..") s = "_";
        string stem = s.Split('.')[0].ToUpperInvariant();
        if (Array.IndexOf(Reserved, stem) >= 0) s = "_" + s;
        if (s.Length > 200) s = s.Substring(0, 200);
        return s;
    }
    static string UniquePath(string dir, string name, NODEID id, bool isDir)
    {
        string p = Path.Combine(dir, name);
        if (!IsTaken(p)) return p;
        // nazwa zajeta przez inny wezel (np. drugi folder "MF" z odczytu SIM vs USIM) - nie scalamy, dodajemy ID wezla
        string ext = isDir ? "" : Path.GetExtension(name);
        string stem = isDir ? name : Path.GetFileNameWithoutExtension(name);
        return Path.Combine(dir, stem + "__node" + id._Val + ext);
    }
    static bool IsTaken(string p)
    {
        if (knownDirs.Contains(p)) return true;
        if (Par) lock (pendingPaths) if (pendingPaths.Contains(p)) return true;
        return Path.Exists(LongPath(p));
    }
    static void EnsureDir(string d)
    {
        if (knownDirs.Contains(d)) return;
        Directory.CreateDirectory(LongPath(d));
        knownDirs.Add(d);
    }
    static string LongPath(string p) { return p.StartsWith(@"\\?\") || p.Length < 240 ? p : @"\\?\" + p; }
    static string ToHex(byte[] b) { var sb = new StringBuilder(); foreach (var x in b) sb.Append(x.ToString("x2")); return sb.ToString(); }
    static string Hex(STATUS s) { return "0x" + ((int)s).ToString("X8"); }
    static string Sha256File(string path) { using (var s = File.OpenRead(path)) using (var h = SHA256.Create()) return ToHex(h.ComputeHash(s)); }
    static void Log(string s) { lock (logLock) { Console.WriteLine(s); log.WriteLine(s); log.Flush(); } }
}
