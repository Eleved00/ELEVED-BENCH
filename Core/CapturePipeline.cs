using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ElevedBench.Core;

/// <summary>
/// Turns raw PresentMon lines into a run: port of CapFrameX CaptureManager.GetAdjustedCaptureData,
/// NormalizeTimes and RecordManager.ConvertPresentDataLinesToSessionRun.
/// </summary>
public static class CapturePipeline
{
    public const string Header = "Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,VidPnSourceId,LayerIndex,AllowsTearing,PresentMode,FrameType,TimeInSeconds,MsBetweenSimulationStart,MsBetweenPresents,MsBetweenDisplayChange,MsInPresentAPI,MsRenderPresentLatency,MsUntilDisplayed,MsPCLatency,CPUStartQPCTimeInMs,MsBetweenAppStart,MsCPUBusy,MsCPUWait,MsGPULatency,MsGPUTime,MsGPUBusy,MsGPUWait,MsAnimationError,AnimationTime,MsFlipDelay,MsInstrumentedLatency,PresentId";

    private static readonly string[] Columns = Header.Split(',');
    public static readonly int ColumnCount = Columns.Length;

    private const int App = 0, Pid = 1, SwapChain = 2;
    private static readonly int
        Sync = Col("SyncInterval"), Layer = Col("LayerIndex"), Tearing = Col("AllowsTearing"), Mode = Col("PresentMode"),
        Type = Col("FrameType"), Between = Col("MsBetweenPresents"), Display = Col("MsBetweenDisplayChange"),
        InApi = Col("MsInPresentAPI"), Until = Col("MsUntilDisplayed"), Latency = Col("MsPCLatency"),
        Start = Col("CPUStartQPCTimeInMs"), Cpu = Col("MsCPUBusy"), Gpu = Col("MsGPUBusy"),
        AnimError = Col("MsAnimationError"), Present = Col("PresentId");

    private static readonly Dictionary<string, int> PresentModes = new()
    {
        ["Unknown"] = 0, ["Hardware: Legacy Flip"] = 1, ["Hardware: Legacy Copy to front buffer"] = 2,
        ["Hardware: Independent Flip"] = 3, ["Composed: Flip"] = 4, ["Composed: Copy with GPU GDI"] = 5,
        ["Composed: Copy with CPU GDI"] = 6, ["Composed: Composition Atlas"] = 7,
        ["Hardware Composed: Independent Flip"] = 8, ["Other"] = 9
    };

    private static int Col(string name) => Array.IndexOf(Columns, name);

    public static double StartSeconds(string[] line) => 0.001 * Num.Parse(line[Start]);

    /// <summary>Selects the frames that belong to the benchmark. The first one is the reference frame and is dropped later.</summary>
    public static List<string[]> Trim(IEnumerable<string[]> archiveLines, IEnumerable<string[]> captureLines, string process, string pid,
        double captureTime, double qpcStart, long unixStartMs, long unixStopMs)
    {
        double wallTime = (double)(unixStopMs - unixStartMs) / 1000.0;
        // Stopped by hand before the timer ran out: use the real duration.
        bool timed = captureTime > 0.0 && !(wallTime < captureTime - 0.2 && wallTime > 0.0);

        bool Mine(string[] l) => l[Pid] == pid && l[App].Replace(".exe", "") == process;
        List<string[]> archive = archiveLines.Where(Mine).ToList();
        List<string[]> capture = captureLines.Where(Mine).ToList();
        if (capture.Count == 0) throw new CaptureException("The game did not present any frame during the benchmark.");

        // Overlays and launchers can own a second swap chain: keep the dominant one.
        var chains = new List<(string Key, int Count)>();
        foreach (var g in archive.Concat(capture).GroupBy(l => l[SwapChain])) chains.Add((g.Key, g.Count()));
        if (chains.Count > 1)
        {
            string main = chains.OrderByDescending(c => c.Count).First().Key;
            archive = archive.Where(l => l[SwapChain] == main).ToList();
            capture = capture.Where(l => l[SwapChain] == main).ToList();
        }
        if (capture.Count == 0) throw new CaptureException("The game did not present any frame during the benchmark.");

        // Join the frames received before the start (ETW delivers them late) with the live ones.
        // CapFrameX gives up when the archive is empty; here the live frames are enough, they contain everything after the start.
        double archiveEnd = archive.Count > 0 ? StartSeconds(archive[^1]) : double.NegativeInfinity;
        int overlap = 0;
        while (overlap < capture.Count && StartSeconds(capture[overlap]) <= archiveEnd) overlap++;
        List<string[]> all = archive.Concat(capture.Skip(overlap)).ToList();

        double first = 0.0;
        for (int i = 0; i < all.Count - 1; i++)
        {
            if (StartSeconds(all[i + 1]) >= qpcStart)
            {
                first = StartSeconds(all[i]);
                break;
            }
        }
        if (first == 0.0) throw new CaptureException("No frames after the start of the benchmark.");

        var result = new List<string[]>();
        if (!timed)
        {
            foreach (string[] line in all)
            {
                double t = StartSeconds(line);
                if (t >= qpcStart && t - first <= wallTime) result.Add(line);
            }
        }
        else
        {
            double offset = 0.0;
            foreach (string[] line in all)
            {
                double t = StartSeconds(line);
                double elapsed = Math.Round(t - first, 3, MidpointRounding.AwayFromZero);
                double limit = Math.Round(captureTime + offset, 3, MidpointRounding.AwayFromZero);
                if (t >= first && elapsed <= limit)
                {
                    result.Add(line);
                    if (result.Count == 2) offset = StartSeconds(result[1]) - first;
                }
            }
        }
        if (result.Count < 3) throw new CaptureException("Too few frames captured.");
        return result;
    }

    public static RunData ToRun(List<string[]> trimmed)
    {
        int n = trimmed.Count - 1; // the reference frame is skipped
        var run = new RunData
        {
            Time = new double[n], Frametime = new double[n], PcLatency = new double[n], InPresentApi = new double[n],
            DisplayChange = new double[n], UntilDisplayed = new double[n], AnimationError = new double[n], GpuActive = new double[n],
            CpuActive = new double[n], PresentMode = new int[n], AllowsTearing = new int[n], SyncInterval = new int[n],
            LayerIndex = new int[n], FrameType = new string[n]
        };
        using SHA1 sha = SHA1.Create();
        double origin = StartSeconds(trimmed[1]);
        double previous = 0.0;
        for (int i = 0; i < n; i++)
        {
            string[] l = trimmed[i + 1];
            string time = "0";
            if (i > 0)
            {
                double t = StartSeconds(l) - origin;
                double nudge = previous != t ? 0.0 : 0.0001; // two frames with the same start time
                previous = t;
                time = Num.Format(1000.0 * (t + nudge));
            }
            string originalStart = l[Start];
            l[Start] = time;
            byte[] text = Encoding.ASCII.GetBytes((i > 0 ? "," : "") + string.Join(",", l));
            sha.TransformBlock(text, 0, text.Length, null, 0);
            l[Start] = originalStart;

            run.Time[i] = Num.Parse(time) * 0.001;
            run.Frametime[i] = D(l[Between], 0.0);
            run.PcLatency[i] = D(l[Latency], double.NaN);
            run.InPresentApi[i] = D(l[InApi], 0.0);
            run.DisplayChange[i] = D(l[Display], 0.0);
            run.UntilDisplayed[i] = D(l[Until], 0.0);
            run.AnimationError[i] = D(l[AnimError], double.NaN);
            run.GpuActive[i] = D(l[Gpu], 0.0);
            run.CpuActive[i] = D(l[Cpu], 0.0);
            run.PresentMode[i] = PresentModes.GetValueOrDefault(l[Mode].Trim());
            run.AllowsTearing[i] = I(l[Tearing], 0);
            run.SyncInterval[i] = I(l[Sync], 0);
            run.FrameType[i] = l[Type];
            run.LayerIndex[i] = ulong.TryParse(l[Present], NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong id) && id != 0 ? I(l[Layer], -1) : -1;
        }
        if (run.LayerIndex.All(x => x < 0)) run.LayerIndex = [];
        sha.TransformFinalBlock([], 0, 0);
        run.Hash = Convert.ToHexString(sha.Hash);
        return run;
    }

    private static double D(string s, double fallback)
        => Num.TryParse(s, out double v) ? v : fallback;

    private static int I(string s, int fallback)
        => int.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out int v) ? v : fallback;

    public static string PresentationModeName(int[] modes)
    {
        int mode = modes.GroupBy(x => x).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
        return mode switch
        {
            1 or 2 => "Fullscreen Exclusive",
            3 or 8 => "Fullscreen Optimized or Borderless",
            4 or 5 => "Windowed or Borderless",
            _ => "Unknown"
        };
    }
}

public sealed class CaptureException(string message) : Exception(message);
