using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ElevedBench.Core;

namespace ElevedBench.UI;

public sealed record MetricRow(string Name, string Fps, string Ms);
public sealed record MetricCell(string Text, GridLength Filled, GridLength Rest, Brush Fill, string Tip);
public sealed record ComparisonRow(string Title, string ResolutionText, string DateText, KeyValuePair<string, string>[] Build, MetricCell[] Bars);
public sealed record LineKey(string Title, string Details, string BuildText, Brush Swatch);

public partial class MainWindow : Window
{
    // Comparison lines: violets only, far apart in lightness and in hue. The key under the chart names each one.
    private static readonly Brush[] Palette = new[] { "#B77BF0", "#E3C6FF", "#6F5BE8", "#E070D8", "#9AA0FF", "#8A3FA8" }.Select(Hex).ToArray();
    private static readonly Brush FrametimeBrush = Hex("#A86BE0"), LatencyBrush = Hex("#1FA67A"), StopBrush = Hex("#D9A8324A");
    private static readonly int[] PresetSeconds = [10, 20, 30, 60, 120];

    private static readonly (string Name, Metric Metric)[] MetricOrder =
    [
        ("Average", Metric.Average), ("1% low average", Metric.Low1Average), ("0.1% low average", Metric.Low0dot1Average),
        ("Max", Metric.Max), ("Min", Metric.Min), ("Median", Metric.Median),
        ("P99", Metric.P99), ("P95", Metric.P95), ("P5", Metric.P5), ("P1", Metric.P1), ("P0.2", Metric.P0dot2), ("P0.1", Metric.P0dot1),
        ("0.2% low average", Metric.Low0dot2Average), ("1% low integral", Metric.Low1Integral), ("0.2% low integral", Metric.Low0dot2Integral),
        ("0.1% low integral", Metric.Low0dot1Integral), ("Adaptive STDEV", Metric.AdaptiveStd)
    ];

    /// <summary>Names and order of the CapFrameX comparison list.</summary>
    private static readonly (string Name, Metric Metric)[] BarChoices =
    [
        ("Maximum", Metric.Max), ("99% percentile", Metric.P99), ("95% percentile", Metric.P95), ("Average", Metric.Average), ("Median", Metric.Median),
        ("5% percentile", Metric.P5), ("1% percentile", Metric.P1), ("0.2% percentile", Metric.P0dot2), ("0.1% percentile", Metric.P0dot1),
        ("1% low average", Metric.Low1Average), ("0.2% low average", Metric.Low0dot2Average), ("0.1% low average", Metric.Low0dot1Average),
        ("1% low integral", Metric.Low1Integral), ("0.2% low integral", Metric.Low0dot2Integral), ("0.1% low integral", Metric.Low0dot1Integral),
        ("Minimum", Metric.Min), ("Adaptive STDEV", Metric.AdaptiveStd)
    ];
    private static readonly Metric[] DefaultBars = [Metric.Average, Metric.Low1Average, Metric.Low0dot1Average];
    private const string NoBar = "None"; // second and third bar only, as in CapFrameX

    private readonly Settings _settings = Settings.Load();
    private readonly PresentMonService _presentMon = new();
    private readonly CaptureEngine _engine = new();
    private readonly ObservableCollection<BenchmarkItem> _items = [];
    private readonly ObservableCollection<GameProcess> _games = [];
    private readonly List<BenchmarkItem> _compared = [];
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    private readonly SoundPlayer _startSound = Tone(880), _stopSound = Tone(520);
    private BenchmarkItem? _analysed, _last;
    private bool _binding, _keyDown, _syncing, _serviceDown, _updatingGames, _userPicked;

    public MainWindow()
    {
        InitializeComponent();
        Benchmarks.ItemsSource = _items;
        Games.ItemsSource = _games;
        foreach (int s in PresetSeconds)
        {
            var b = new RadioButton { Style = (Style)FindResource("Seg"), Content = s + " s", Tag = s, GroupName = "Preset", Padding = new Thickness(10, 0, 10, 0) };
            b.Checked += (_, _) => { if (!_syncing) Seconds.Text = s.ToString(); };
            Presets.Children.Add(b);
        }
        Seconds.Text = _settings.Seconds.ToString(CultureInfo.InvariantCulture);
        HotkeyButton.Content = _settings.HotkeyName;
        if (_settings.Width >= MinWidth && _settings.Height >= MinHeight)
        {
            Width = Math.Min(_settings.Width, SystemParameters.WorkArea.Width);
            Height = Math.Min(_settings.Height, SystemParameters.WorkArea.Height);
        }
        if (_settings.Maximized) WindowState = WindowState.Maximized;
        MyBuild.ItemsSource = BenchmarkItem.BuildOf("…", "…", "…", "…");
        SetUpMetrics();

        _presentMon.Line += _engine.OnLine;
        _presentMon.Failed += m => Dispatcher.BeginInvoke(() => ServiceFailed(m));
        _engine.StateChanged += () => Dispatcher.BeginInvoke(OnEngineState);
        _engine.Completed += s => Dispatcher.BeginInvoke(() => OnCompleted(s));
        _engine.Error += m => Dispatcher.BeginInvoke(() => Say(m));
        _timer.Tick += (_, _) => OnTick();

        SourceInitialized += OnSource;
        StateChanged += (_, _) => FitToState();
        Loaded += OnLoaded;
        Closing += OnClosing;
        TabRecord.IsChecked = true;
    }

    // ---------- window ----------

    private void OnSource(object? sender, EventArgs e)
    {
        nint hwnd = new WindowInteropHelper(this).Handle;
        var source = HwndSource.FromHwnd(hwnd)!;
        source.CompositionTarget.BackgroundColor = Colors.Transparent;
        source.AddHook(Hook);
        // The caption buttons are ours: without WS_SYSMENU, Windows does not draw its own behind the glass.
        const int GWL_STYLE = -16, WS_SYSMENU = 0x80000;
        Native.SetWindowLongPtrW(hwnd, GWL_STYLE, Native.GetWindowLongPtrW(hwnd, GWL_STYLE) & ~(nint)WS_SYSMENU);
        int dark = 1, round = 2, acrylic = 3;
        Native.DwmSetWindowAttribute(hwnd, 20, ref dark, 4);
        Native.DwmSetWindowAttribute(hwnd, 33, ref round, 4);
        if (Native.DwmSetWindowAttribute(hwnd, 38, ref acrylic, 4) != 0) Background = Hex("#0B0810"); // before Windows 11 22H2
        RegisterKeyboard(hwnd);
        FitToState();
    }

    private void FitToState()
    {
        bool max = WindowState == WindowState.Maximized;
        Root.Margin = new Thickness(max ? 8 : 0); // a maximized window extends 8 px past the screen
        MaxIcon.Data = Geometry.Parse(max ? "M3.5,3.5 V1.5 H10.5 V8.5 H8.5 M1.5,3.5 H8.5 V10.5 H1.5 Z" : "M2,2 H10 V10 H2 Z");
        UpdateTimer();
    }

    private void OnMinimize(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximize(object s, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnClose(object s, RoutedEventArgs e) => Close();

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try { _presentMon.Start(); }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { ServiceFailed(ex.Message); }
        HardwareInfo hw = await Task.Run(() => HardwareInfo.Current);
        MyBuild.ItemsSource = BenchmarkItem.BuildOf(hw.Gpu, hw.Cpu, hw.Ram, hw.Motherboard);
        List<BenchmarkItem> found = await Task.Run(ReadCaptures);
        foreach (BenchmarkItem item in found) if (_items.All(i => i.Path != item.Path)) _items.Add(item);
        UpdateListHint();
        OnEngineState();
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _timer.Stop();
        if (!RestoreBounds.IsEmpty) (_settings.Width, _settings.Height) = (RestoreBounds.Width, RestoreBounds.Height);
        _settings.Maximized = WindowState == WindowState.Maximized;
        SaveSettings();
        Hide();
        _presentMon.Dispose();
    }

    // ---------- start / stop key: raw input, no keyboard hook, no added input lag ----------

    private static unsafe void RegisterKeyboard(nint hwnd)
    {
        var device = new Native.RAWINPUTDEVICE { UsagePage = 1, Usage = 6, Flags = 0x100, Hwnd = hwnd }; // INPUTSINK
        Native.RegisterRawInputDevices(&device, 1, (uint)sizeof(Native.RAWINPUTDEVICE));
    }

    private unsafe nint Hook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg != 0x00FF) return 0; // WM_INPUT
        Native.RAWINPUTKEY input;
        uint size = (uint)sizeof(Native.RAWINPUTKEY);
        uint read = Native.GetRawInputData(lParam, 0x10000003, &input, ref size, (uint)sizeof(Native.RAWINPUTHEADER));
        if (read == uint.MaxValue || input.Header.Type != 1 || input.Key.VKey != _settings.HotkeyVk) return 0;
        bool down = (input.Key.Flags & 1) == 0;
        if (down && !_keyDown && !_binding) StartStop(true);
        _keyDown = down;
        return 0;
    }

    private void OnRebind(object sender, RoutedEventArgs e)
    {
        _binding = true;
        HotkeyButton.Content = "Press a key…";
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (_binding)
        {
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            e.Handled = true;
            if (key != Key.Escape)
            {
                _settings.HotkeyVk = KeyInterop.VirtualKeyFromKey(key);
                _settings.HotkeyName = key.ToString();
                SaveSettings();
            }
            HotkeyButton.Content = _settings.HotkeyName;
            _keyDown = true; // wait for the release before it can start a benchmark
            Dispatcher.BeginInvoke(() => { _binding = false; OnEngineState(); }, DispatcherPriority.Background);
        }
        base.OnPreviewKeyDown(e);
    }

    // ---------- record ----------

    private double? ReadSeconds()
        => double.TryParse(Seconds.Text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double s) && s <= 86400 ? s : null;

    private void OnSecondsChanged(object sender, TextChangedEventArgs e)
    {
        double? s = ReadSeconds();
        _syncing = true;
        foreach (RadioButton b in Presets.Children) b.IsChecked = s == (int)b.Tag;
        _syncing = false;
        if (!IsLoaded) return;
        if (s is { } value && value != _settings.Seconds)
        {
            _settings.Seconds = value;
            SaveSettings();
        }
        RefreshStart();
    }

    private void OnGameSelected(object sender, SelectionChangedEventArgs e)
    {
        // Must never lead back to OnTick: that rebuilds this list, which changes the selection again.
        RefreshStart();
        if (_updatingGames || Games.SelectedItem is not GameProcess g) return;
        _userPicked = true;
        RememberGame(g);
    }

    private void RememberGame(GameProcess game)
    {
        if (_settings.LastGame == game.Name) return;
        _settings.LastGame = game.Name;
        SaveSettings();
    }

    private void SaveSettings()
    {
        if (_settings.Save() is { } error) Say("The settings could not be saved: " + error);
    }

    private void RefreshStart()
    {
        CaptureState state = _engine.State;
        StartButton.IsEnabled = state == CaptureState.Recording
            || (state == CaptureState.Idle && !_serviceDown && Games.SelectedItem != null && ReadSeconds() != null);
    }
    private void OnStartStop(object sender, RoutedEventArgs e) => StartStop(false);

    private void StartStop(bool fromKey)
    {
        if (_engine.State == CaptureState.Recording)
        {
            _ = _engine.StopAsync();
            return;
        }
        if (_engine.State != CaptureState.Idle) return;
        if (ReadSeconds() is not { } seconds) { Say("Enter the duration in seconds."); return; }

        // From the key the game is the program in front; otherwise the one selected in the list.
        GameProcess? target = null;
        if (fromKey)
        {
            List<GameProcess> all = _engine.GetProcesses();
            uint front = Native.ForegroundPid();
            target = all.Where(p => p.Pid == front).Cast<GameProcess?>().FirstOrDefault() ?? (all.Count == 1 ? all[0] : null);
            if (target == null && Games.SelectedItem is GameProcess s && all.Contains(s)) target = s;
        }
        else if (Games.SelectedItem is GameProcess selected) target = selected;
        if (target is not { } game) { Say(_games.Count > 1 ? "Select the game to record." : "No game detected yet."); return; }
        RememberGame(game);
        _engine.Start(game, seconds);
        _startSound.Play();
    }

    private void OnEngineState()
    {
        CaptureState state = _engine.State;
        bool idle = state == CaptureState.Idle;
        DurationRow.IsEnabled = HotkeyButton.IsEnabled = Games.IsEnabled = idle;
        StartButton.Content = state switch { CaptureState.Recording => $"Stop   ({_settings.HotkeyName})", CaptureState.Processing => "Processing…", _ => $"Start benchmark   ({_settings.HotkeyName})" };
        StartButton.Background = state == CaptureState.Recording ? StopBrush : (Brush)FindResource("Primary");
        RefreshStart();
        MiniStatus.Visibility = idle ? Visibility.Collapsed : Visibility.Visible;
        if (state == CaptureState.Recording) Say($"Recording {_engine.Target.Name}");
        else if (state == CaptureState.Processing)
        {
            _stopSound.Play();
            Say("Collecting the last frames…");
            MiniStatusText.Text = "Processing";
        }
        else
        {
            Clock.Text = "";
            Progress.Width = 0;
        }
        UpdateTimer();
        OnTick();
    }

    private void UpdateTimer()
    {
        // While the game is in front the window updates once per second, minimized it does nothing it can avoid.
        bool recording = _engine.State == CaptureState.Recording;
        _timer.Interval = TimeSpan.FromMilliseconds(recording && IsActive ? 100 : 1000);
        bool needed = recording || (WindowState != WindowState.Minimized && TabRecord.IsChecked == true);
        if (needed != _timer.IsEnabled) _timer.IsEnabled = needed;
    }

    protected override void OnActivated(EventArgs e) { base.OnActivated(e); UpdateTimer(); }
    protected override void OnDeactivated(EventArgs e) { base.OnDeactivated(e); UpdateTimer(); }

    private int _ticks;
    private void OnTick()
    {
        if (_engine.State == CaptureState.Recording)
        {
            if (++_ticks % (IsActive ? 10 : 1) == 0) _engine.SampleResolution();
            if (WindowState == WindowState.Minimized) return;
            double t = _engine.Elapsed, total = _engine.CaptureTime;
            string text = total > 0 ? $"{Math.Min(t, total):0.0} / {total:0.#} s" : $"{t:0.0} s";
            Clock.Text = text;
            MiniStatusText.Text = "Recording  " + text;
            Progress.Width = total > 0 && Progress.Parent is FrameworkElement track ? track.ActualWidth * Math.Clamp(t / total, 0, 1) : 0;
            return;
        }
        if (_engine.State != CaptureState.Idle || TabRecord.IsChecked != true) return;
        List<GameProcess> now = _engine.GetProcesses();
        if (!now.SequenceEqual(_games))
        {
            _updatingGames = true;
            // Only the differences: the selected game stays selected while others come and go.
            for (int i = _games.Count - 1; i >= 0; i--) if (!now.Contains(_games[i])) _games.RemoveAt(i);
            for (int i = 0; i < now.Count; i++) if (i >= _games.Count || _games[i] != now[i]) _games.Insert(i, now[i]);
            if (Games.SelectedItem == null) _userPicked = false;
            if (!_userPicked)
            {
                // The game used last time wins over whatever happened to be detected first.
                int last = now.FindIndex(p => p.Name == _settings.LastGame);
                if (last >= 0) Games.SelectedIndex = last;
                else if (now.Count == 1) Games.SelectedIndex = 0;
            }
            _updatingGames = false;
            RefreshStart();
        }
        GameHint.Text = _serviceDown ? "Capture is not available." : _games.Count switch
        {
            0 => "Start your game: it appears here by itself.",
            1 => "Detected.",
            _ => Games.SelectedItem != null ? "Detected. Select another one if this is not the game." : "More than one program is drawing frames: select the game."
        };
    }

    private void Say(string text) => Status.Text = text;

    private void ServiceFailed(string message)
    {
        _serviceDown = true;
        OnEngineState();
        Say("PresentMon stopped. " + message.Split('\n')[0].Trim());
    }

    private void OnCompleted(Session session)
    {
        try
        {
            Directory.CreateDirectory(Storage.Captures);
            string path = Storage.NewCapturePath(session.Info.ProcessName);
            SessionFile.Save(path, session);
            var item = new BenchmarkItem(path, session.Info);
            item.Keep(session);
            _items.Insert(0, item);
            UpdateListHint();
            ShowLast(item);
            Say($"Saved: {item.Stats.Count} frames in {session.Duration.ToString("0.00", CultureInfo.InvariantCulture)} s");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Say("The benchmark could not be saved: " + ex.Message); }
    }

    private void ShowLast(BenchmarkItem item)
    {
        if (_last != null && _last != item) ReleaseIfUnused(_last, true);
        _last = item;
        LastTitle.Text = item.Title;
        LastSub.Text = item.ResolutionText;
        LastAvg.Text = F(item.Stats.Fps(Metric.Average)) + " FPS";
        LastLow1.Text = F(item.Stats.Fps(Metric.Low1Average));
        LastLow01.Text = F(item.Stats.Fps(Metric.Low0dot1Average));
        LastChart.SetSeries([FrametimeSeries(item, FrametimeBrush, 1.2)], "ms");
        LastEmpty.Visibility = Visibility.Collapsed;
        LastResult.Visibility = Visibility.Visible;
    }

    private void OnOpenLast(object sender, RoutedEventArgs e)
    {
        if (_last == null) return;
        TabAnalysis.IsChecked = true;
        Analyse(_last);
    }

    // ---------- saved benchmarks ----------

    private static List<BenchmarkItem> ReadCaptures()
    {
        var list = new List<BenchmarkItem>();
        if (!Directory.Exists(Storage.Captures)) return list;
        foreach (string file in Directory.EnumerateFiles(Storage.Captures, "*.json"))
        {
            try { list.Add(new BenchmarkItem(file, SessionFile.Load(file, infoOnly: true).Info)); }
            catch (Exception e) when (IsBadFile(e)) { }
        }
        return list.OrderByDescending(i => i.Info.CreationDate).ToList();
    }

    private static bool IsBadFile(Exception e) => e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or InvalidOperationException;

    private void OnTab(object sender, RoutedEventArgs e)
    {
        PageRecord.Visibility = Show(TabRecord);
        PageComparison.Visibility = Show(TabComparison);
        PageAnalysis.Visibility = Show(TabAnalysis);
        RefreshSelection();
        UpdateListHint();
        UpdateTimer();
        if (TabComparison.IsChecked == true) DrawComparison();
        static Visibility Show(RadioButton b) => b.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateListHint()
    {
        ListCount.Text = _items.Count > 0 ? _items.Count.ToString() : "";
        ListHint.Text = _items.Count == 0 ? "Your benchmarks are saved here."
            : TabComparison.IsChecked == true ? "Click to add or remove from the chart."
            : "Click to open in Analysis.";
    }

    /// <summary>The list highlights what the current page shows.</summary>
    private void RefreshSelection()
    {
        bool comparison = TabComparison.IsChecked == true;
        foreach (BenchmarkItem i in _items)
        {
            i.IsActive = comparison ? _compared.Contains(i) : TabAnalysis.IsChecked == true && i == _analysed;
            i.Swatch = comparison && ModeBars.IsChecked != true && i.Slot >= 0 ? Palette[i.Slot] : null;
        }
    }

    private void OnBenchmarkClick(object sender, MouseButtonEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d != null && d != sender; d = VisualTreeHelper.GetParent(d))
            if (d is Button) return; // the delete button
        e.Handled = true;
        ((ListBoxItem)sender).Focus();
        if (((ListBoxItem)sender).DataContext is BenchmarkItem item) Use(item);
    }

    private void OnBenchmarkKey(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is not ListBoxItem { DataContext: BenchmarkItem item }) return;
        if (e.Key is Key.Enter or Key.Space) { Use(item); e.Handled = true; }
        else if (e.Key == Key.Delete) { Delete(item); e.Handled = true; }
    }

    private void Use(BenchmarkItem item)
    {
        try { _ = item.Stats; }
        catch (Exception ex) when (IsBadFile(ex))
        {
            MessageBox.Show(this, "This file cannot be read.\n" + ex.Message, "ELEVED BENCH");
            return;
        }
        if (TabComparison.IsChecked == true) ToggleComparison(item);
        else
        {
            TabAnalysis.IsChecked = true;
            Analyse(item);
        }
    }

    private void ReleaseIfUnused(BenchmarkItem item, bool leavingLast = false)
    {
        if (item != _analysed && !_compared.Contains(item) && (leavingLast || item != _last)) item.Release();
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is BenchmarkItem item) Delete(item);
    }

    private void Delete(BenchmarkItem item)
    {
        try
        {
            if (File.Exists(item.Path))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(item.Path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException) { return; }
        _items.Remove(item);
        if (_compared.Remove(item)) { item.Slot = -1; DrawComparison(); }
        if (_analysed == item) { _analysed = null; AnalysisBody.Visibility = Visibility.Collapsed; AnalysisEmpty.Visibility = Visibility.Visible; }
        if (_last == item) { _last = null; LastResult.Visibility = Visibility.Collapsed; LastEmpty.Visibility = Visibility.Visible; }
        UpdateListHint();
    }

    private void OnImport(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Captures (*.json)|*.json", Multiselect = true, Title = "Import ELEVED BENCH or CapFrameX captures" };
        if (dialog.ShowDialog(this) != true) return;
        var bad = new List<string>();
        foreach (string file in dialog.FileNames)
        {
            try
            {
                Session s = SessionFile.Load(file);
                Directory.CreateDirectory(Storage.Captures);
                string target = Path.Combine(Storage.Captures, Path.GetFileName(file));
                if (_items.Any(i => string.Equals(i.Path, target, StringComparison.OrdinalIgnoreCase))) continue;
                File.Copy(file, target, false);
                int at = _items.TakeWhile(i => i.Info.CreationDate > s.Info.CreationDate).Count();
                _items.Insert(at, new BenchmarkItem(target, s.Info));
            }
            catch (Exception ex) when (IsBadFile(ex)) { bad.Add(Path.GetFileName(file)); }
        }
        UpdateListHint();
        if (bad.Count > 0) MessageBox.Show(this, "These files are not valid captures:\n" + string.Join("\n", bad), "ELEVED BENCH");
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(Storage.Captures);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Storage.Captures}\"") { UseShellExecute = true })?.Dispose();
    }

    // ---------- comparison ----------

    private void ToggleComparison(BenchmarkItem item)
    {
        if (_compared.Remove(item))
        {
            item.Slot = -1;
            ReleaseIfUnused(item);
        }
        else
        {
            if (_compared.Count == Palette.Length)
            {
                MessageBox.Show(this, $"Up to {Palette.Length} benchmarks can be compared at once. Remove one first.", "ELEVED BENCH");
                return;
            }
            // A colour belongs to its benchmark and does not change when others are removed.
            item.Slot = Enumerable.Range(0, Palette.Length).First(s => _compared.All(c => c.Slot != s));
            _compared.Add(item);
        }
        RefreshSelection();
        DrawComparison();
    }

    private void OnMode(object sender, RoutedEventArgs e) 
    {
        if (!IsLoaded) return;
        RefreshSelection(); // the list shows the line colours only when there are lines
        DrawComparison();
    }

    private ComboBox[] MetricBoxes => [Metric1, Metric2, Metric3];

    private void SetUpMetrics()
    {
        string[] saved = _settings.BarMetrics is { Length: 3 } m ? m : [];
        ComboBox[] boxes = MetricBoxes;
        _syncing = true;
        for (int i = 0; i < boxes.Length; i++)
        {
            foreach ((string name, _) in BarChoices) boxes[i].Items.Add(name);
            if (i > 0) boxes[i].Items.Add(NoBar);
            int at = saved.Length == 0 ? -1 : i > 0 && saved[i] == NoBar ? BarChoices.Length : Array.FindIndex(BarChoices, c => c.Metric.ToString() == saved[i]);
            boxes[i].SelectedIndex = at >= 0 ? at : Array.FindIndex(BarChoices, c => c.Metric == DefaultBars[i]);
        }
        _syncing = false;
    }

    private void OnMetricPicked(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        _settings.BarMetrics = MetricBoxes.Select(b => b.SelectedIndex < BarChoices.Length ? BarChoices[b.SelectedIndex].Metric.ToString() : NoBar).ToArray();
        SaveSettings();
        DrawComparison();
    }

    private void DrawComparison()
    {
        bool bars = ModeBars.IsChecked == true, fps = ModeFps.IsChecked == true, any = _compared.Count > 0;
        ComparisonTitle.Text = bars ? "Metrics" : fps ? "FPS over time (500 ms average)" : "Frametime";
        ComparisonEmpty.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        MetricsPicker.Visibility = bars ? Visibility.Visible : Visibility.Collapsed;
        BarsView.Visibility = bars && any ? Visibility.Visible : Visibility.Collapsed;
        LinesView.Visibility = !bars && any ? Visibility.Visible : Visibility.Collapsed;

        if (!bars || !any)
        {
            ComparisonRows.ItemsSource = null;
            ComparisonChart.SetSeries(_compared.Select(i =>
            {
                if (!fps) return FrametimeSeries(i, Palette[i.Slot], 1.2);
                (double[] x, double[] y) = i.Session.GetAveragedFps();
                return new ChartSeries(NameOf(i), Palette[i.Slot], x, y, 2);
            }).ToList(), fps ? "FPS" : "ms");
            LineKeys.ItemsSource = _compared.Select(i => new LineKey(i.Title, $"   {i.ResolutionText}  ·  {i.DateText}",
                "   " + string.Join("  ·  ", i.Build.Select(b => b.Value)), Palette[i.Slot])).ToList();
            return;
        }

        var shown = MetricBoxes.Where(b => b.SelectedIndex < BarChoices.Length).Select(b => (Choice: BarChoices[b.SelectedIndex], Fill: (Brush)b.Tag)).ToArray();
        // One scale for every bar, so lengths can be compared between benchmarks.
        double top = Math.Max(1, _compared.SelectMany(i => shown.Select(s => i.Stats.Fps(s.Choice.Metric))).Where(double.IsFinite).DefaultIfEmpty(1).Max());
        ComparisonRows.ItemsSource = _compared.Select(i => new ComparisonRow(i.Title, i.ResolutionText, "   ·   " + i.DateText, i.Build,
            shown.Select(s =>
            {
                double v = i.Stats.Fps(s.Choice.Metric), share = double.IsFinite(v) ? Math.Clamp(v / top, 0, 1) : 0;
                return new MetricCell(F(v), new GridLength(share, GridUnitType.Star), new GridLength(1 - share, GridUnitType.Star), s.Fill, $"{s.Choice.Name}: {F(v)} FPS");
            }).ToArray())).ToList();
    }

    /// <summary>Several runs of the same game are told apart by their time.</summary>
    private string NameOf(BenchmarkItem i)
        => _compared.Count(c => c.Title == i.Title) > 1 ? $"{i.Title}  {i.Info.CreationDate.ToLocalTime():d/M HH:mm}" : i.Title;

    private ChartSeries FrametimeSeries(BenchmarkItem i, Brush brush, double thickness)
    {
        (IList<double> x, IList<double> y) = i.Session.GetFrames();
        return new ChartSeries(_compared.Contains(i) ? NameOf(i) : "Frametime", brush, x.ToArray(), y.ToArray(), thickness);
    }

    // ---------- analysis ----------

    private void Analyse(BenchmarkItem item)
    {
        BenchmarkItem? previous = _analysed;
        _analysed = item;
        if (previous != null && previous != item) ReleaseIfUnused(previous);
        RefreshSelection();
        AnalysisEmpty.Visibility = Visibility.Collapsed;
        AnalysisBody.Visibility = Visibility.Visible;

        Session session = item.Session;
        FrameStats stats = item.Stats;
        AnalysisTitle.Text = item.Title;
        AnalysisSub.Text = string.Join("   ·   ", new[]
        {
            item.ResolutionText, $"{stats.Count} frames in {session.Duration.ToString("0.00", CultureInfo.InvariantCulture)} s",
            item.Info.PresentationMode, item.DateText
        }.Where(s => s.Length > 0));
        AnalysisBuild.Text = string.Join("  ·  ", item.Build.Select(b => b.Value));

        (IList<double> x, IList<double> y) = session.GetFrames();
        var series = new List<ChartSeries> { new("Frametime", FrametimeBrush, x.ToArray(), y.ToArray(), 1.2) };
        double? latency = session.GetPcLatency();
        if (latency is { } ms)
        {
            (double[] lx, double[] ly) = session.GetLatencyPoints();
            series.Add(new ChartSeries("PC latency", LatencyBrush, lx, ly, 1.4));
            LatencyText.Text = $"PC latency, average {F(ms)} ms";
        }
        else LatencyText.Text = "PC latency: not reported by this game";
        LatencyText.ToolTip = latency == null ? "The value comes from the game itself (NVIDIA Reflex or PC Latency Stats). CapFrameX has the same limit." : null;
        LatencyKey.Opacity = latency == null ? 0.3 : 1;
        AnalysisChart.SetSeries(series, "ms");

        MetricGrid.ItemsSource = MetricOrder.Select(m => new MetricRow(m.Name, F(stats.Fps(m.Metric)), F(stats.Frametime(m.Metric)) + " ms")).ToList();

        Smoothness s = stats.GetSmoothness();
        SmoothBar.Children.Clear();
        SmoothBar.ColumnDefinitions.Clear();
        foreach ((double share, string color) in new[] { (s.SmoothPercent, "#6C4CB6"), (s.LowFpsPercent, "#D0822A"), (s.StutterPercent, "#E5484D") })
        {
            if (share <= 0) continue;
            SmoothBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(share, GridUnitType.Star), MinWidth = 4 });
            var part = new Border { Background = Hex(color), CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 2, 0) };
            Grid.SetColumn(part, SmoothBar.ColumnDefinitions.Count - 1);
            SmoothBar.Children.Add(part);
        }
        SmoothText.Text = Part("Smooth", s.SmoothSeconds, s.SmoothPercent);
        LowText.Text = Part("Low FPS", s.LowFpsSeconds, s.LowFpsPercent);
        StutterText.Text = Part("Stuttering", s.StutterSeconds, s.StutterPercent);
        static string Part(string name, double seconds, double percent)
            => FormattableString.Invariant($"{name}  {seconds:0.00} s ({percent:0.0}%)");
    }

    // ---------- helpers ----------

    private static string F(double v) => double.IsNaN(v) ? "–" : v.ToString("0.0", CultureInfo.InvariantCulture);

    private static Brush Hex(string color)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        b.Freeze();
        return b;
    }

    /// <summary>Short sine tone: tells the player that the recording started or ended.</summary>
    private static SoundPlayer Tone(double frequency)
    {
        const int rate = 22050, samples = rate * 14 / 100;
        var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream, System.Text.Encoding.ASCII, true))
        {
            w.Write("RIFF".ToCharArray()); w.Write(36 + samples * 2); w.Write("WAVEfmt ".ToCharArray()); w.Write(16); w.Write((short)1); w.Write((short)1);
            w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data".ToCharArray()); w.Write(samples * 2);
            for (int i = 0; i < samples; i++)
                w.Write((short)(Math.Sin(2 * Math.PI * frequency * i / rate) * 6000 * Math.Sin(Math.PI * i / samples)));
        }
        stream.Position = 0;
        var player = new SoundPlayer(stream);
        player.Load();
        return player;
    }
}
