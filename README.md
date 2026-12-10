# XryExtract: eksport drzewa plików z kontenera .xry (MSAB XRY / XAMN)

Narzędzie odtwarza drzewo katalogów i plików zapisane w pliku `.xry` jako zwykłe katalogi i pliki na dysku.
Do tego tworzy manifest z hashami oraz raport ze wszystkimi węzłami.

## Dlaczego przez biblioteki MSAB

Format `.xry` to kontener sekcji (`XRY` → `SEC/MET`, `SEC/DAT`, `SEC/MAP`, `SEC/DID`, `SEC/HSH`, ...).
Każda sekcja składa się z segmentów `SEG ... seg`. **Dane segmentów są szyfrowane**: entropia około 8 bit/B,
a każdy segment ma 16-bajtowy tag. Nie da się ich odczytać samym parserem struktury.
Dlatego XryExtract odczytuje dane przez rdzeń MSAB (`XryCoreClr.dll` + `XryCore.dll`), czyli tak samo jak XAMN.
Biblioteki są wyciągane z Twojej kopii `XAMN Viewer.exe`. Narzędzie ich nie zawiera.

## Wymagania (Windows)

* .NET Runtime 8 lub nowszy (`dotnet --list-runtimes`). SDK nie jest potrzebne.
* `XAMN Viewer.exe`, np. ten dołączany do eksportu sprawy.
* Python 3, tylko do jednorazowego `setup_libs.py`.

## Instalacja (jednorazowo)

```
python setup_libs.py "D:\...\XAMN Viewer.exe"    -> lib\XryCore.dll, XryCoreClr.dll, Ijwhost.dll, VC++ runtime
build.cmd                                             -> lib\XryExtract.dll (kompilator csc z .NET Framework, jest w Windows)
```

`build.cmd` bierze zestawy referencyjne z zainstalowanego .NET 8 Runtime (`%ProgramFiles%\dotnet\shared\Microsoft.NETCore.App\8.*`).
Jeśli runtime jest gdzie indziej, ustaw zmienną `XRY_REFS` na katalog z `System.Private.CoreLib.dll` dla .NET 8.

Katalog `lib\` nie jest częścią repozytorium: zawiera biblioteki MSAB i runtime VC++ wyciągnięte z Twojej kopii XAMN Viewer.

## Użycie

```
xry_extract.cmd <plik.xry> <katalog_wyjsciowy> [--password HASLO] [--no-tree] [--hash-source] [--threads N | --procs N]
```

Program można uruchamiać z dowolnego miejsca. Ścieżki ze spacjami trzeba podać w cudzysłowie.

### Parametry wymagane

| parametr | do czego służy |
|---|---|
| `<plik.xry>` | plik sprawy XRY/XAMN do wypakowania |
| `<katalog_wyjsciowy>` | folder, do którego trafi drzewo plików i raporty; jeśli nie istnieje, program go utworzy |

### Parametry opcjonalne

| parametr | co robi | kiedy użyć |
|---|---|---|
| `--password HASLO` | otwiera plik `.xry` zabezpieczony hasłem (hasło trafia do biblioteki MSAB) | gdy ekstrakcja ma ustawione hasło; bez niego taki plik się nie otworzy i program zgłosi błąd |
| `--no-tree` | nie tworzy `_tree.txt`, czyli pełnego zrzutu wszystkich węzłów XRY z właściwościami (wiadomości, kontakty, połączenia, ...); pliki, manifest i log powstają normalnie | przy dużych telefonach (w teście na telefonie z Androidem `_tree.txt` miał 1,2 GB), gdy potrzebne są tylko pliki |
| `--threads N` | eksport wielowątkowy: przechodzenie drzewa i nazewnictwo zostają w wątku głównym, a odczyt danych, hashe i zapis plików robi N wątków roboczych, każdy z własnym uchwytem do pliku `.xry`; domyślnie 1 | w praktyce **nie przyspiesza**: biblioteka MSAB wpuszcza do otwierania strumieni tylko jeden wątek naraz, zob. „Eksport równoległy” niżej; zamiast tego użyj `--procs` |
| `--procs N` | eksport wieloprocesowy: przechodzenie drzewa, nazewnictwo i manifest zostają w procesie głównym, a odczyt danych, hashe i zapis plików robi N osobnych procesów `XryExtract`, każdy z własną kopią biblioteki MSAB i własnym uchwytem do pliku `.xry`; domyślnie 1; nie łączy się z `--threads` | przy dużych ekstrakcjach; wynik (pliki i `_manifest.csv`) jest identyczny jak w trybie 1 procesu, zob. „Eksport równoległy” niżej |
| `--hash-source` | liczy SHA-256 pliku `.xry` przed eksportem i po nim; zapisuje oba wyniki w `_extract_log.txt` z oznaczeniem `[ZGODNY]` albo `[ROZNY!]` | gdy dokumentacja ma zawierać dowód, że eksport nie zmienił pliku źródłowego; kosztuje dwukrotne przeczytanie całego pliku, co przy dużych ekstrakcjach wydłuża pracę |

### Kody wyjścia

Przydają się przy uruchamianiu programu w skryptach:

* `0`: eksport zakończony bez problemów.
* `3`: eksport się zakończył, ale wystąpiły błędy albo prawdziwe niezgodności hashy (`MISMATCH`); szczegóły są w logu i manifeście.
* `1` lub `2`: zła składnia albo nie udało się otworzyć pliku (np. złe hasło, uszkodzony plik).

### Przykłady

```
xry_extract.cmd "D:\sprawy\karta_SIM.xry" "D:\eksporty\SIM"
xry_extract.cmd "D:\sprawy\telefon.xry" "D:\eksporty\telefon" --no-tree --hash-source
xry_extract.cmd "D:\sprawy\zabezpieczony.xry" "D:\eksporty\zabezp" --password "Tajne123"
```

Na dysku docelowym potrzeba mniej więcej dwukrotności rozmiaru pliku `.xry` (zob. „Telefony” niżej).

## Wynik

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

## Telefony (pełne ekstrakcje)

Sprawdzone na pełnej ekstrakcji telefonu z Androidem (`.xry` 56 GB, 1,48 mln węzłów). Eksport trwał około 1,5 godziny i dał
1 010 655 plików w 50 708 folderach o łącznym rozmiarze około 90,6 GB.
Wynik weryfikacji: 1 010 329 plików OK, 326 plików ABX_DECODED, 0 niezgodności i 0 błędów.

* Eksport zajmuje więcej miejsca niż plik `.xry`, ponieważ kontener jest kompresowany i deduplikowany.
  Zarezerwuj mniej więcej dwukrotność rozmiaru pliku.
* `_tree.txt` przy telefonie ma ponad 1 GB. Jeśli raport nie jest potrzebny, użyj `--no-tree`.
* `_other_views\` zawiera pliki spoza drzewa systemu plików, np. archiwa i zdjęcia wygenerowane przez XRY
  oraz pliki z widoków Pictures, Databases i Event log.

## Eksport równoległy (`--procs`)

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
* Program antywirusowy skanuje każdy zapisywany plik. Wykluczenie folderu docelowego (np. `Add-MpPreference -ExclusionPath 'S:\xry'`
  jako administrator) chroni też eksport przed cichym usunięciem przez antywirus plików uznanych za złośliwe (np. APK),
  ale wtedy ten folder nie jest skanowany.

## Uwagi śledcze

* Rdzeń otwiera plik do odczytu i nie zapisuje nic obok pliku `.xry`. Używa cache w `%LOCALAPPDATA%\MSAB\XRY\Caches`.
* Status `0x60000384 "File was created with a newer data version"` jest ostrzeżeniem, nie błędem: plik jest
  nowszy niż rdzeń z danej wersji XAMN Viewer. Mimo to wszystkie dane są odczytywane, co potwierdza weryfikacja hashy.
* Pliki `.xrycase` (całe sprawy) nie są jeszcze obsługiwane. Eksportuj pojedyncze pliki `.xry` z katalogu sprawy.

## Licencja

Kod XryExtract jest udostępniony na licencji MIT (plik `LICENSE`).
Licencja nie obejmuje bibliotek MSAB (`XryCore.dll`, `XryCoreClr.dll`) ani innych plików z XAMN Viewer.
Repozytorium ich nie zawiera. Korzystając z nich, stosujesz się do warunków licencji MSAB.
