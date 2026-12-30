# ELEVED BENCH

A very light benchmark tool that guarantees 100% accuracy with less performance losing.

## Screenshots

![Benchmark](images/image.png)

![Resources](images/image2.png)

![Frametime and Analysis](images/image3.png)

- Download `ElevedBench.exe` from Releases and run it from any folder: it is a single file and nothing has to be installed.
- Windows 10 (1903 or later) or 11, 64-bit: it uses the .NET Framework 4.8 included in Windows. Administrator rights are needed by PresentMon, which reads the frame events of Windows.
- `BUILD.bat` builds `dist\ElevedBench.exe` from the source (needs the .NET 10 SDK).
- Benchmarks are saved in `Documents\ELEVED BENCH\Captures`, in json format.
- Start / stop key, duration, last game and window size are saved at once in `Documents\ELEVED BENCH\settings.json`.
- PC latency is shown only when the game reports it (NVIDIA Reflex / PC Latency Stats).
