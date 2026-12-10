@echo off
rem Kompilacja XryExtract kompilatorem C# z .NET Framework (jest w kazdym Windows)
rem do zestawu .NET 8 (uruchamiany runtime'em: dotnet XryExtract.dll).
rem Zestawy referencyjne bierze z zainstalowanego .NET 8 Runtime (albo z katalogu wskazanego w XRY_REFS).
setlocal
cd /d "%~dp0"
if not exist lib\XryCoreClr.dll (
  echo Brak lib\XryCoreClr.dll - najpierw uruchom: python setup_libs.py "sciezka\XAMN Viewer.exe"
  exit /b 1
)
set "R=%XRY_REFS%"
if not defined R for /d %%D in ("%ProgramFiles%\dotnet\shared\Microsoft.NETCore.App\8.*") do set "R=%%~D"
if not defined R (
  echo Brak .NET 8 Runtime w "%ProgramFiles%\dotnet\shared\Microsoft.NETCore.App\8.*"
  echo Zainstaluj .NET 8 Runtime albo ustaw XRY_REFS na katalog z System.Private.CoreLib.dll dla .NET 8.
  exit /b 1
)
if not exist "%R%\System.Private.CoreLib.dll" ( echo Brak "%R%\System.Private.CoreLib.dll" & exit /b 1 )
echo Referencje: %R%
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /nostdlib /noconfig /platform:x64 /optimize+ ^
  /out:lib\XryExtract.dll ^
  "/r:%R%\System.Private.CoreLib.dll" "/r:%R%\System.Runtime.dll" "/r:%R%\System.Collections.dll" ^
  "/r:%R%\System.Console.dll" "/r:%R%\System.Security.Cryptography.dll" "/r:%R%\System.Runtime.InteropServices.dll" ^
  "/r:%R%\System.Diagnostics.Process.dll" "/r:%R%\System.ComponentModel.Primitives.dll" ^
  /r:lib\XryCoreClr.dll src\XryExtract.cs
if errorlevel 1 exit /b 1
> lib\XryExtract.runtimeconfig.json echo {"runtimeOptions":{"tfm":"net8.0","rollForward":"LatestMajor","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"}}}
echo OK: lib\XryExtract.dll
