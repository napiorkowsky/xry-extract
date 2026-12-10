@echo off
rem Uzycie: xry_extract.cmd "plik.xry" "katalog_wyjsciowy" [--password HASLO] [--no-tree] [--hash-source] [--threads N | --procs N]
dotnet "%~dp0lib\XryExtract.dll" %*
