using System.Diagnostics;

namespace ElevedBench.Core;

public readonly record struct GameProcess(string Name, uint Pid)
{
    public override string ToString() => Name; // read by screen readers
}

public enum CaptureState { Idle, Recording, Processing }

/// <summary>Port of CapFrameX CaptureManager: rolling archive of recent frames, start/stop, 2.5 s tail to receive late ETW data.</summary>
public sealed class CaptureEngine
{
    private const int ArchiveLength = 500;
    private const int TailMs = 2500, MaxTailMs = 6000;

    private readonly object _gate = new();
    private readonly Queue<string> _archive = new(ArchiveLength);
    private readonly HashSet<GameProcess> _processes = [];
    private List<string> _capture = [];
    private bool _fillArchive = true, _recordLines, _headerSeen;

    private GameProcess _target;
    private double _captureTime, _qpcStart;
    private long _unixStart;
    private CancellationTokenSource? _timer;
    private (int W, int H) _resolution;

    public CaptureState State { get; private set; }
    public GameProcess Target => _target;
    public double CaptureTime => _captureTime;
    public double Elapsed => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency - _qpcStart;

    /// <summary>Raised on a background thread when the state changes.</summary>
    public event Action? StateChanged;
    public event Action<Session>? Completed;
    public event Action<string>? Error;

    public void OnLine(string line)
    {
        lock (_gate)
        {
            if (!_headerSeen)
            {
                _headerSeen = true; // first line is the CSV header
                return;
            }
            if (_fillArchive)
            {
                if (_archive.Count >= ArchiveLength) _archive.Dequeue();
                _archive.Enqueue(line);
            }
            if (_recordLines)
            {
                _capture.Add(line);
                // Once a frame of the game is in both lists they overlap: the archive can stop.
                if (_fillArchive && PidOf(line, out _) == _target.Pid) _fillArchive = false;
            }
            else
            {
                uint pid = PidOf(line, out int nameLength);
                if (pid != 0 && !Contains(line, nameLength, pid))
                    _processes.Add(new GameProcess(line[..nameLength].Replace(".exe", ""), pid));
            }
        }
    }

    private static uint PidOf(string line, out int nameLength)
    {
        nameLength = line.IndexOf(',');
        int end = line.IndexOf(',', nameLength + 1);
        return uint.TryParse(line.Substring(nameLength + 1, end - nameLength - 1), out uint pid) ? pid : 0;
    }

    private bool Contains(string line, int nameLength, uint pid)
    {
        foreach (GameProcess p in _processes)
            if (p.Pid == pid && p.Name.Length <= nameLength && string.CompareOrdinal(line, 0, p.Name, 0, p.Name.Length) == 0) return true;
        return false;
    }

    /// <summary>Running programs that are presenting frames, without the ignored ones.</summary>
    public List<GameProcess> GetProcesses()
    {
        List<GameProcess> all;
        lock (_gate) all = [.. _processes];
        List<GameProcess> dead = all.Where(p => !Native.IsAlive(p.Pid)).ToList();
        if (dead.Count > 0) lock (_gate) foreach (GameProcess p in dead) _processes.Remove(p);
        return all.Except(dead).Where(p => !ProcessNames.IsIgnored(p.Name)).OrderBy(p => p.Name).ThenBy(p => p.Pid).ToList();
    }

    public void Start(GameProcess target, double seconds)
    {
        if (State != CaptureState.Idle) return;
        _qpcStart = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        _target = target;
        _captureTime = seconds;
        _resolution = default;
        _unixStart = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        lock (_gate)
        {
            _capture = new List<string>(8192);
            _recordLines = true;
        }
        SetState(CaptureState.Recording);
        SampleResolution();
        _timer = new CancellationTokenSource();
        if (seconds > 0.0) _ = AutoStop(seconds, _timer.Token);
    }

    private async Task AutoStop(double seconds, CancellationToken token)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(seconds), token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        await StopAsync().ConfigureAwait(false);
    }

    /// <summary>Keeps the last valid size: the window is gone or minimized if the player leaves the game at the end.</summary>
    public void SampleResolution()
    {
        (int w, int h, _) = Native.MainWindow(_target.Pid);
        if (w > 0 && h > 0 && (_resolution.W == 0 || Native.ForegroundPid() == _target.Pid)) _resolution = (w, h);
    }

    public async Task StopAsync()
    {
        lock (_gate)
        {
            if (State != CaptureState.Recording) return;
            State = CaptureState.Processing;
        }
        long unixStop = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        double qpcStop = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        _timer?.Cancel();
        StateChanged?.Invoke();
        SampleResolution();
        // CapFrameX always waits 2.5 s, but PresentMon can deliver a frame later than that and the end would be cut off.
        // Same frames selected, only never truncated: wait until a frame that started after the stop has arrived.
        await Task.Delay(TailMs).ConfigureAwait(false);
        for (int waited = TailMs; waited < MaxTailMs && !ReceivedUpTo(qpcStop) && Native.IsAlive(_target.Pid); waited += 50)
            await Task.Delay(50).ConfigureAwait(false);

        List<string> capture;
        string[] archive;
        lock (_gate)
        {
            _recordLines = false;
            capture = _capture;
            archive = _archive.ToArray();
            _capture = [];
            _archive.Clear();
            _fillArchive = true;
        }
        try
        {
            RunData run = CapturePipeline.ToRun(CapturePipeline.Trim(
                archive.Select(l => l.Split(',')), capture.Select(l => l.Split(',')),
                _target.Name, _target.Pid.ToString(), _captureTime, _qpcStart, _unixStart, unixStop));
            HardwareInfo hw = HardwareInfo.Current;
            Completed?.Invoke(new Session
            {
                Runs = [run],
                Info = new SessionInfo
                {
                    GameName = ProcessNames.GameName(_target.Name, _target.Pid),
                    ProcessName = _target.Name + ".exe",
                    Processor = hw.Cpu, Gpu = hw.Gpu, SystemRam = hw.Ram, Motherboard = hw.Motherboard,
                    Os = hw.Os, GpuDriver = hw.GpuDriver,
                    PresentationMode = CapturePipeline.PresentationModeName(run.PresentMode),
                    Resolution = _resolution.W > 0 ? $"{_resolution.W}x{_resolution.H}" : ""
                }
            });
        }
        catch (Exception e)
        {
            Error?.Invoke(e is CaptureException ? e.Message : "The capture could not be processed: " + e.Message);
        }
        finally { SetState(CaptureState.Idle); }
    }

    private bool ReceivedUpTo(double qpc)
    {
        lock (_gate)
        {
            for (int i = _capture.Count - 1; i >= 0; i--)
                if (PidOf(_capture[i], out _) == _target.Pid) return CapturePipeline.StartSeconds(_capture[i].Split(',')) > qpc;
            return false;
        }
    }

    private void SetState(CaptureState state)
    {
        State = state;
        StateChanged?.Invoke();
    }
}
