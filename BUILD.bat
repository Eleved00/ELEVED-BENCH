@echo off
rem Builds ELEVED BENCH as one file, dist\ElevedBench.exe. Needs the .NET 10 SDK.
cd /d "%~dp0"
dotnet build -c Release -o dist
rmdir /s /q bin obj 2>nul
