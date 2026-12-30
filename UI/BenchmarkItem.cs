using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using ElevedBench.Core;

namespace ElevedBench.UI;

/// <summary>One saved benchmark. Frames are read from disk only when they are shown.</summary>
public sealed class BenchmarkItem(string path, SessionInfo info) : INotifyPropertyChanged
{
    private Brush? _swatch;
    private bool _active;
    private Session? _session;
    private FrameStats? _stats;

    public string Path { get; } = path;
    public SessionInfo Info { get; } = info;

    public string Title => Info.GameName.Length > 0 ? Info.GameName : Info.ProcessName;
    public override string ToString() => $"{Title}, {Subtitle}"; // read by screen readers
    public string ResolutionText => Info.Resolution.Length > 0 ? Info.Resolution.Replace("x", " × ") : "Resolution unknown";
    public string DateText => Info.CreationDate.ToLocalTime().ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture);
    public string Subtitle => $"{(Info.Resolution.Length > 0 ? ResolutionText + "  ·  " : "")}{DateText}";
    public KeyValuePair<string, string>[] Build => BuildOf(Info.Gpu, Info.Processor, Info.SystemRam, Info.Motherboard);

    public static KeyValuePair<string, string>[] BuildOf(string gpu, string cpu, string ram, string board)
        => [new("GPU", Or(gpu)), new("CPU", Or(cpu)), new("RAM", Or(ram)), new("Board", Or(board))];

    private static string Or(string s) => string.IsNullOrWhiteSpace(s) ? "Unknown" : s;

    public Session Session => _session ??= SessionFile.Load(Path);
    public FrameStats Stats => _stats ??= Session.GetStats();
    public void Keep(Session session) => _session = session;
    /// <summary>Drops the frames from memory.</summary>
    public void Release() { _session = null; _stats = null; }

    public int Slot { get; set; } = -1;

    public Brush? Swatch
    {
        get => _swatch;
        set { _swatch = value; Changed(nameof(Swatch)); Changed(nameof(SwatchVisibility)); }
    }
    public Visibility SwatchVisibility => _swatch == null ? Visibility.Collapsed : Visibility.Visible;

    public bool IsActive
    {
        get => _active;
        set { _active = value; Changed(nameof(IsActive)); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
