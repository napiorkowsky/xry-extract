# XryExtract: export the file tree from an .xry container (MSAB XRY / XAMN)

[Wersja polska poniżej / Polish version below](#wersja-polska)

The tool rebuilds the directory and file tree stored in an `.xry` file as ordinary folders and files on disk.
It also writes a manifest with hashes and a report listing every node.

## Why the MSAB libraries

The `.xry` format is a container of sections (`XRY` → `SEC/MET`, `SEC/DAT`, `SEC/MAP`, `SEC/DID`, `SEC/HSH`, ...).
Each section consists of `SEG ... seg` segments. **Segment data is encrypted**: entropy is about 8 bits/byte,
and every segment carries a 16-byte tag. A structure parser alone cannot read it.
XryExtract therefore reads the data through the MSAB core (`XryCoreClr.dll` + `XryCore.dll`), the same way XAMN does.
The libraries are extracted from your own copy of `XAMN Viewer.exe`. The tool does not include them.

## Requirements (Windows)

* .NET Runtime 8 or newer (`dotnet --list-runtimes`). The SDK is not needed.
* `XAMN Viewer.exe`, e.g. the one shipped with a case export.
* Python 3, only for the one-time `setup_libs.py`.

## Installation (one time)

```
python setup_libs.py "D:\...\XAMN Viewer.exe"    -> lib\XryCore.dll, XryCoreClr.dll, Ijwhost.dll, VC++ runtime
build.cmd                                         -> lib\XryExtract.dll (csc compiler from .NET Framework, built into Windows)
```

`build.cmd` takes the reference assemblies from the installed .NET 8 Runtime (`%ProgramFiles%\dotnet\shared\Microsoft.NETCore.App\8.*`).
If the runtime is somewhere else, set the `XRY_REFS` variable to the folder containing `System.Private.CoreLib.dll` for .NET 8.

The `lib\` folder is not part of the repository: it holds the MSAB libraries and the VC++ runtime extracted from your copy of XAMN Viewer.

## Usage

```
xry_extract.cmd <file.xry> <output_folder> [--password PASSWORD] [--no-tree] [--hash-source] [--threads N | --procs N]
```

The program can be run from any folder. Put paths containing spaces in quotes.

### Required arguments

| argument | purpose |
|---|---|
| `<file.xry>` | the XRY/XAMN case file to extract |
| `<output_folder>` | folder that receives the file tree and reports; created if it does not exist |

### Options

| option | what it does | when to use it |
|---|---|---|
| `--password PASSWORD` | opens a password-protected `.xry` file (the password is passed to the MSAB library) | when the extraction has a password; without it such a file will not open and the program reports an error |
| `--no-tree` | skips `_tree.txt`, the full dump of all XRY nodes with their properties (messages, contacts, calls, ...); files, manifest and log are written as usual | for large phones (in the Android phone test `_tree.txt` was 1.2 GB), when you only need the files |
| `--threads N` | multi-threaded export: tree walking and naming stay on the main thread, while reading data, hashing and writing files are done by N worker threads, each with its own handle to the `.xry` file; default 1 | in practice it **does not speed things up**: the MSAB library lets only one thread at a time open data streams, see "Parallel export" below; use `--procs` instead |
| `--procs N` | multi-process export: tree walking, naming and the manifest stay in the main process, while reading data, hashing and writing files are done by N separate `XryExtract` processes, each with its own copy of the MSAB library and its own handle to the `.xry` file; default 1; cannot be combined with `--threads` | for large extractions; the result (files and `_manifest.csv`) is identical to single-process mode, see "Parallel export" below |
| `--hash-source` | computes the SHA-256 of the `.xry` file before and after the export and writes both to `_extract_log.txt`, marked `[ZGODNY]` (match) or `[ROZNY!]` (different) | when the documentation must prove that the export did not change the source file; it reads the whole file twice, which adds time on large extractions |

### Exit codes

Useful when running the program from scripts:

* `0`: the export finished without problems.
* `3`: the export finished, but there were errors or real hash mismatches (`MISMATCH`); details are in the log and the manifest.
* `1` or `2`: wrong syntax, or the file could not be opened (e.g. wrong password, damaged file).

### Examples

```
xry_extract.cmd "D:\cases\sim_card.xry" "D:\exports\SIM"
xry_extract.cmd "D:\cases\phone.xry" "D:\exports\phone" --no-tree --hash-source --procs 16
xry_extract.cmd "D:\cases\protected.xry" "D:\exports\protected" --password "Secret123"
```

The target disk needs roughly twice the size of the `.xry` file (see "Phones" below).

## Output

```
<output>\
  files\                 tree from the "Folders" view (Folder/File nodes), e.g. files\MF\ICCID, files\ADF\IMSI
  _other_views\<view>\   files (File nodes) that are not part of the folder hierarchy (if any)
  _manifest.csv          one row per folder and file (UTF-8 with BOM, separator ';')
  _tree.txt              full node tree with all properties (contacts, SMS, device info, ...)
  _extract_log.txt       log: file version, GUID, open status, summary
```

The log is written in Polish (e.g. `Podsumowanie` = summary, `plikow` = files, `BLAD` = error, `UWAGA` = warning).

`_manifest.csv` columns: `image; node_id; relative_path; size; md5; sha1; sha256; md5_xry; sha1_xry; hash_check; deleted; xry_path; properties`.
Values of `hash_check`:

* `OK`: the hash computed from the exported bytes matches the hash stored by XRY.
* `ABX_DECODED`: an Android Binary XML file (e.g. `settings_*.xml`, `recent_tasks/*.xml`). XRY stores it
  decoded to text XML, while its MD5/SHA1 refer to the original binary from the phone. The original is not in the container;
  this was checked with every read method of the core. This is not an export error.
* `MISMATCH`: a real mismatch that needs checking. The exit code is then 3.
* `no_data` or `no_reference`: no data, or no reference hash.

Naming rules:

* Characters not allowed in Windows (`<>:"/\|?*`) are replaced with `_`.
* When two different nodes have the same name (e.g. a second `MF` folder from the SIM read next to the USIM read, or three `EXT5` files),
  the next one gets a `__node<ID>` suffix. Nothing is merged or overwritten.
* A file that has child nodes (e.g. an unpacked archive) gets a `<file>.contents\` folder next to it.

## Phones (full extractions)

Tested on a full extraction of an Android phone (`.xry` 56 GB, 1.48 million nodes). The export took about 1.5 hours and produced
1,010,655 files in 50,708 folders, about 90.6 GB in total.
Verification: 1,010,329 files OK, 326 files ABX_DECODED, 0 mismatches and 0 errors.

* The export takes more space than the `.xry` file, because the container is compressed and deduplicated.
  Reserve roughly twice the file size.
* For a phone, `_tree.txt` is over 1 GB. If you do not need the report, use `--no-tree`.
* `_other_views\` holds files outside the file-system tree, e.g. archives and pictures generated by XRY,
  and files from the Pictures, Databases and Event log views.

## Parallel export (`--procs`)

Within a single process, the MSAB library lets only one thread at a time open data streams.
That is why `--threads` does not speed up the export, and with many small files it clearly slows it down. The threads wait
for each other and also block the main thread.

`--procs N` avoids this lock:

* The main process walks the tree, reads metadata, assigns names, creates folders and writes the manifest.
  It does this in the same order as in single-process mode, so file names (including `__node<ID>` suffixes) and `_manifest.csv` are identical.
* Reading data, hashing and writing files are done by N worker processes. Each has its own copy of the MSAB library
  and its own handle to the `.xry` file. Worker processes only read the source file.
* If a worker process dies, the main process logs it (`BLAD: proces roboczy ... zakonczyl prace`),
  removes any partly written file and exports the files that process had queued itself.
* Files are still hashed and compared with the XRY hashes exactly as in single-process mode.

Measurements (Windows, 32 CPU threads, NVMe disk; `--no-tree`; Defender exclusion on the working folder):

| extraction | mode | time | result |
|---|---|---|---|
| Android phone (full extraction), `.xry` 15.7 GB, 681,162 files / 40.7 GB | 1 process | 38 min 55 s | 681,162 × hash OK |
| | `--threads 16` | 95 min 39 s | identical manifest |
| | `--procs 8` | 17 min 8 s (2.3× faster) | identical manifest |
| | `--procs 16` | **14 min 48 s** (2.6× faster) | identical manifest |
| iPhone app backup, `.xry` 2.2 GB, 18,048 files / 4 GB | 1 process | 1 min 56 s | 18,048 × hash OK |
| | `--threads 8` | 1 min 26 s | identical manifest |
| | `--procs 8` | 2 min 2 s | identical manifest |

Conclusions:

* For large phone extractions (hundreds of thousands of files) use `--procs 8` to `--procs 16`. Above 16 the gain will be small.
* The speed-up has a limit: the main process alone reads metadata and walks the tree (about 11 min in the Android test).
  This stage cannot be split without changing the naming order.
* With small `.xry` files, or with a few very large files (e.g. an app backup with a single 2 GB file),
  `--procs` brings nothing: a single file is always exported by a single process.
* Each worker process loads its own copy of the `.xry` index (1–3 GB of RAM per process for a phone).
* Antivirus software scans every file written. Excluding the target folder (e.g. `Add-MpPreference -ExclusionPath 'D:\exports'`
  as administrator) also protects the export from the antivirus silently removing files it flags as malicious (e.g. APKs),
  but that folder is then not scanned.

## Forensic notes

* The core opens the file read-only and writes nothing next to the `.xry` file. It uses a cache in `%LOCALAPPDATA%\MSAB\XRY\Caches`.
* Status `0x60000384 "File was created with a newer data version"` is a warning, not an error: the file is
  newer than the core of the given XAMN Viewer version. All data is still read, as the hash verification confirms.
* `.xrycase` files (whole cases) are not supported yet. Export the individual `.xry` files from the case folder.

## License

The XryExtract code is released under the MIT license (`LICENSE` file).
The license does not cover the MSAB libraries (`XryCore.dll`, `XryCoreClr.dll`) or any other files from XAMN Viewer.
The repository does not contain them. When you use them, the MSAB license terms apply.

---

## Wersja polska

**XryExtract: eksport drzewa plików z kontenera .xry (MSAB XRY / XAMN)**

Narzędzie odtwarza drzewo katalogów i plików zapisane w pliku `.xry` jako zwykłe katalogi i pliki na dysku.
Do tego tworzy manifest z hashami oraz raport ze wszystkimi węzłami.

### Dlaczego przez biblioteki MSAB

Format `.xry` to kontener sekcji (`XRY` → `SEC/MET`, `SEC/DAT`, `SEC/MAP`, `SEC/DID`, `SEC/HSH`, ...).
Każda sekcja składa się z segmentów `SEG ... seg`. **Dane segmentów są szyfrowane**: entropia około 8 bit/B,
a każdy segment ma 16-bajtowy tag. Nie da się ich odczytać samym parserem struktury.
Dlatego XryExtract odczytuje dane przez rdzeń MSAB (`XryCoreClr.dll` + `XryCore.dll`), czyli tak samo jak XAMN.
Biblioteki są wyciągane z Twojej kopii `XAMN Viewer.exe`. Narzędzie ich nie zawiera.

### Wymagania (Windows)

* .NET Runtime 8 lub nowszy (`dotnet --list-runtimes`). SDK nie jest potrzebne.
* `XAMN Viewer.exe`, np. ten dołączany do eksportu sprawy.
* Python 3, tylko do jednorazowego `setup_libs.py`.

### Instalacja (jednorazowo)

```
python setup_libs.py "D:\...\XAMN Viewer.exe"    -> lib\XryCore.dll, XryCoreClr.dll, Ijwhost.dll, VC++ runtime
build.cmd                                             -> lib\XryExtract.dll (kompilator csc z .NET Framework, jest w Windows)
```

`build.cmd` bierze zestawy referencyjne z zainstalowanego .NET 8 Runtime (`%ProgramFiles%\dotnet\shared\Microsoft.NETCore.App\8.*`).
Jeśli runtime jest gdzie indziej, ustaw zmienną `XRY_REFS` na katalog z `System.Private.CoreLib.dll` dla .NET 8.

Katalog `lib\` nie jest częścią repozytorium: zawiera biblioteki MSAB i runtime VC++ wyciągnięte z Twojej kopii XAMN Viewer.

### Użycie

```
xry_extract.cmd <plik.xry> <katalog_wyjsciowy> [--password HASLO] [--no-tree] [--hash-source] [--threads N | --procs N]
```

Program można uruchamiać z dowolnego miejsca. Ścieżki ze spacjami trzeba podać w cudzysłowie.

#### Parametry wymagane

| parametr | do czego służy |
|---|---|
| `<plik.xry>` | plik sprawy XRY/XAMN do wypakowania |
| `<katalog_wyjsciowy>` | folder, do którego trafi drzewo plików i raporty; jeśli nie istnieje, program go utworzy |

#### Parametry opcjonalne

| parametr | co robi | kiedy użyć |
|---|---|---|
| `--password HASLO` | otwiera plik `.xry` zabezpieczony hasłem (hasło trafia do biblioteki MSAB) | gdy ekstrakcja ma ustawione hasło; bez niego taki plik się nie otworzy i program zgłosi błąd |
| `--no-tree` | nie tworzy `_tree.txt`, czyli pełnego zrzutu wszystkich węzłów XRY z właściwościami (wiadomości, kontakty, połączenia, ...); pliki, manifest i log powstają normalnie | przy dużych telefonach (w teście na telefonie z Androidem `_tree.txt` miał 1,2 GB), gdy potrzebne są tylko pliki |
| `--threads N` | eksport wielowątkowy: przechodzenie drzewa i nazewnictwo zostają w wątku głównym, a odczyt danych, hashe i zapis plików robi N wątków roboczych, każdy z własnym uchwytem do pliku `.xry`; domyślnie 1 | w praktyce **nie przyspiesza**: biblioteka MSAB wpuszcza do otwierania strumieni tylko jeden wątek naraz, zob. „Eksport równoległy” niżej; zamiast tego użyj `--procs` |
| `--procs N` | eksport wieloprocesowy: przechodzenie drzewa, nazewnictwo i manifest zostają w procesie głównym, a odczyt danych, hashe i zapis plików robi N osobnych procesów `XryExtract`, każdy z własną kopią biblioteki MSAB i własnym uchwytem do pliku `.xry`; domyślnie 1; nie łączy się z `--threads` | przy dużych ekstrakcjach; wynik (pliki i `_manifest.csv`) jest identyczny jak w trybie 1 procesu, zob. „Eksport równoległy” niżej |
| `--hash-source` | liczy SHA-256 pliku `.xry` przed eksportem i po nim; zapisuje oba wyniki w `_extract_log.txt` z oznaczeniem `[ZGODNY]` albo `[ROZNY!]` | gdy dokumentacja ma zawierać dowód, że eksport nie zmienił pliku źródłowego; kosztuje dwukrotne przeczytanie całego pliku, co przy dużych ekstrakcjach wydłuża pracę |

#### Kody wyjścia

Przydają się przy uruchamianiu programu w skryptach:

* `0`: eksport zakończony bez problemów.
* `3`: eksport się zakończył, ale wystąpiły błędy albo prawdziwe niezgodności hashy (`MISMATCH`); szczegóły są w logu i manifeście.
* `1` lub `2`: zła składnia albo nie udało się otworzyć pliku (np. złe hasło, uszkodzony plik).

#### Przykłady

```
xry_extract.cmd "D:\sprawy\karta_SIM.xry" "D:\eksporty\SIM"
xry_extract.cmd "D:\sprawy\telefon.xry" "D:\eksporty\telefon" --no-tree --hash-source
xry_extract.cmd "D:\sprawy\zabezpieczony.xry" "D:\eksporty\zabezp" --password "Tajne123"
```

Na dysku docelowym potrzeba mniej więcej dwukrotności rozmiaru pliku `.xry` (zob. „Telefony” niżej).

### Wynik

```
<wyjście>\
  files\                 drzewo z widoku "Folders" (węzły Folder/File), np. files\MF\ICCID, files\ADF\IMSI
  _other_views\<widok>\  pliki (File), które nie należą do hierarchii folderów (jeśli są)
  _manifest.csv          wiersz na każdy folder i plik (UTF-8 BOM, separator ';')
  _tree.txt              pełne drzewo węzłów ze wszystkimi właściwościami (kontakty, SMS, info o urządzeniu, ...)
  _extract_log.txt       log: wersja pliku, GUID, status otwarcia, podsumowanie
```

Kolumny `_manifest.csv`: `image; node_id; relative_path; size; md5; sha1; sha256; md5_xry; sha1_xry; hash_check; deleted; xry_path; properties`.
Wartości `hash_check`:

* `OK`: hash wyliczony z wyeksportowanych bajtów zgadza się z hashem zapisanym przez XRY.
* `ABX_DECODED`: plik Android Binary XML (np. `settings_*.xml`, `recent_tasks/*.xml`). XRY przechowuje go
  zdekodowanego do tekstowego XML, a jego MD5/SHA1 dotyczą oryginału binarnego z telefonu. Oryginału nie ma w kontenerze;
  sprawdzono to wszystkimi metodami odczytu rdzenia. To nie jest błąd eksportu.
* `MISMATCH`: rzeczywista niezgodność, którą trzeba sprawdzić. Kod wyjścia wynosi wtedy 3.
* `no_data` lub `no_reference`: brak danych albo brak hasha referencyjnego.

Zasady nazewnictwa:

* Znaki niedozwolone w Windows (`<>:"/\|?*`) są zamieniane na `_`.
* Gdy dwa różne węzły mają tę samą nazwę (np. drugi folder `MF` z odczytu SIM obok odczytu USIM albo trzy pliki `EXT5`),
  kolejny dostaje sufiks `__node<ID>`. Nic nie jest scalane ani nadpisywane.
* Plik, który ma węzły-dzieci (np. rozpakowane archiwum), dostaje obok katalog `<plik>.contents\`.

### Telefony (pełne ekstrakcje)

Sprawdzone na pełnej ekstrakcji telefonu z Androidem (`.xry` 56 GB, 1,48 mln węzłów). Eksport trwał około 1,5 godziny i dał
1 010 655 plików w 50 708 folderach o łącznym rozmiarze około 90,6 GB.
Wynik weryfikacji: 1 010 329 plików OK, 326 plików ABX_DECODED, 0 niezgodności i 0 błędów.

* Eksport zajmuje więcej miejsca niż plik `.xry`, ponieważ kontener jest kompresowany i deduplikowany.
  Zarezerwuj mniej więcej dwukrotność rozmiaru pliku.
* `_tree.txt` przy telefonie ma ponad 1 GB. Jeśli raport nie jest potrzebny, użyj `--no-tree`.
* `_other_views\` zawiera pliki spoza drzewa systemu plików, np. archiwa i zdjęcia wygenerowane przez XRY
  oraz pliki z widoków Pictures, Databases i Event log.

### Eksport równoległy (`--procs`)

Biblioteka MSAB w obrębie jednego procesu wpuszcza do otwierania strumieni danych tylko jeden wątek naraz.
Dlatego `--threads` nie przyspiesza eksportu, a przy wielu małych plikach wyraźnie go spowalnia. Wątki czekają
na siebie nawzajem i blokują przy tym także wątek główny.

`--procs N` omija tę blokadę:

* Proces główny przechodzi drzewo, czyta metadane, nadaje nazwy, tworzy katalogi i zapisuje manifest.
  Robi to w tej samej kolejności co w trybie 1 procesu, więc nazwy plików (także sufiksy `__node<ID>`) i `_manifest.csv` są identyczne.
* Odczyt danych, hashe i zapis plików wykonuje N procesów roboczych. Każdy ma własną kopię biblioteki MSAB
  i własny uchwyt do pliku `.xry`. Procesy robocze tylko czytają plik źródłowy.
* Jeśli proces roboczy padnie, proces główny wpisze to do logu (`BLAD: proces roboczy ... zakonczyl prace`),
  usunie ewentualnie niedokończony plik i sam wyeksportuje pliki, które ten proces miał w kolejce.
* Pliki są nadal hashowane i porównywane z hashami XRY tak samo jak w trybie 1 procesu.

Pomiary (Windows, 32 wątki CPU, dysk NVMe; `--no-tree`; Defender z wykluczeniem folderu roboczego):

| ekstrakcja | tryb | czas | wynik |
|---|---|---|---|
| telefon z Androidem (pełna ekstrakcja), `.xry` 15,7 GB, 681 162 pliki / 40,7 GB | 1 proces | 38 min 55 s | 681 162 × hash OK |
| | `--threads 16` | 95 min 39 s | manifest identyczny |
| | `--procs 8` | 17 min 8 s (2,3× szybciej) | manifest identyczny |
| | `--procs 16` | **14 min 48 s** (2,6× szybciej) | manifest identyczny |
| kopia aplikacji z iPhone'a, `.xry` 2,2 GB, 18 048 plików / 4 GB | 1 proces | 1 min 56 s | 18 048 × hash OK |
| | `--threads 8` | 1 min 26 s | manifest identyczny |
| | `--procs 8` | 2 min 2 s | manifest identyczny |

Wnioski:

* Przy dużych ekstrakcjach telefonów (setki tysięcy plików) używaj `--procs 8` do `--procs 16`. Powyżej 16 zysk będzie już niewielki.
* Przyspieszenie ma swój limit: proces główny sam czyta metadane i przechodzi drzewo (w teście z Androidem ok. 11 min).
  Tego etapu nie da się rozdzielić bez zmiany kolejności nazewnictwa.
* Przy małych plikach `.xry` albo przy kilku bardzo dużych plikach (np. kopia aplikacji z jednym plikiem 2 GB)
  `--procs` nic nie daje: jeden plik zawsze eksportuje jeden proces.
* Każdy proces roboczy ładuje własną kopię indeksu pliku `.xry` (przy telefonie 1–3 GB RAM na proces).
* Program antywirusowy skanuje każdy zapisywany plik. Wykluczenie folderu docelowego (np. `Add-MpPreference -ExclusionPath 'D:\eksporty'`
  jako administrator) chroni też eksport przed cichym usunięciem przez antywirus plików uznanych za złośliwe (np. APK),
  ale wtedy ten folder nie jest skanowany.

### Uwagi śledcze

* Rdzeń otwiera plik do odczytu i nie zapisuje nic obok pliku `.xry`. Używa cache w `%LOCALAPPDATA%\MSAB\XRY\Caches`.
* Status `0x60000384 "File was created with a newer data version"` jest ostrzeżeniem, nie błędem: plik jest
  nowszy niż rdzeń z danej wersji XAMN Viewer. Mimo to wszystkie dane są odczytywane, co potwierdza weryfikacja hashy.
* Pliki `.xrycase` (całe sprawy) nie są jeszcze obsługiwane. Eksportuj pojedyncze pliki `.xry` z katalogu sprawy.

### Licencja

Kod XryExtract jest udostępniony na licencji MIT (plik `LICENSE`).
Licencja nie obejmuje bibliotek MSAB (`XryCore.dll`, `XryCoreClr.dll`) ani innych plików z XAMN Viewer.
Repozytorium ich nie zawiera. Korzystając z nich, stosujesz się do warunków licencji MSAB.
