# ELEVED BENCH

Lightweight frametime benchmark. Same capture method and same formulas as CapFrameX 1.9.1.5.

- Download `ElevedBench.exe` from Releases and run it from any folder: it is a single file and nothing has to be installed.
- Windows 10 (1903 or later) or 11, 64-bit: it uses the .NET Framework 4.8 included in Windows. Administrator rights are needed by PresentMon, which reads the frame events of Windows.
- `BUILD.bat` builds `dist\ElevedBench.exe` from the source (needs the .NET 10 SDK).
- Benchmarks are saved in `Documents\ELEVED BENCH\Captures`, in the CapFrameX JSON format.
- Start / stop key, duration, last game and window size are saved at once in `Documents\ELEVED BENCH\settings.json`.
- PC latency is shown only when the game reports it (NVIDIA Reflex / PC Latency Stats), as in CapFrameX.

CapFrameX and PresentMon are MIT licensed: see `THIRD-PARTY-NOTICES.txt`.
