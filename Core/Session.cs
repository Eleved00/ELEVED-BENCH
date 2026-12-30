using System.Globalization;
using System.IO;
using System.Text;

namespace ElevedBench.Core;

public sealed class SessionInfo
{
    public string Id = Guid.NewGuid().ToString();
    public string GameName = "", ProcessName = "";
    public DateTime CreationDate = DateTime.UtcNow;
    public string Processor = "", Gpu = "", SystemRam = "", Motherboard = "";
    public string Os = "", GpuDriver = "", PresentationMode = "", Resolution = "";
}

/// <summary>Per-frame columns of one run (same names and meaning as the CapFrameX capture data).</summary>
public sealed class RunData
{
    public string Hash = "";
    public double[] Time = [], Frametime = [], PcLatency = [];
    // Only written to disk, never needed again once a file is loaded:
    public double[] InPresentApi = [], DisplayChange = [], UntilDisplayed = [], AnimationError = [], GpuActive = [], CpuActive = [];
    public int[] PresentMode = [], AllowsTearing = [], SyncInterval = [], LayerIndex = [];
    public string[] FrameType = [];
}

public sealed class Session
{
    public SessionInfo Info = new();
    public List<RunData> Runs = [];

    private List<double>? _x, _y;

    /// <summary>Frame start times and frametimes after the CapFrameX validity filter.</summary>
    public (IList<double> Time, IList<double> Frametime) GetFrames()
    {
        if (_x == null || _y == null)
        {
            double[] t = Runs.SelectMany(r => r.Time).ToArray();
            double[] f = Runs.SelectMany(r => r.Frametime).ToArray();
            int n = Math.Min(t.Length, f.Length);
            double end = t.Length > 0 ? t[^1] : 0.0;
            _x = new List<double>(n);
            _y = new List<double>(n);
            for (int i = 0; i < n; i++)
            {
                if (t[i] >= 0.0 && t[i] <= end && f[i] > 0.0 && !double.IsInfinity(f[i]))
                {
                    _x.Add(t[i]);
                    _y.Add(f[i]);
                }
            }
        }
        return (_x, _y);
    }

    public FrameStats GetStats() => new(GetFrames().Frametime);

    public double Duration => Runs.Count > 0 && Runs[^1].Time.Length > 0 ? Runs[^1].Time[^1] : 0.0;

    /// <summary>Average PC latency in ms, or null when the game does not report it (CapFrameX rule: at least 40% valid frames).</summary>
    public double? GetPcLatency()
    {
        if (Runs.Count == 0) return null;
        foreach (RunData run in Runs)
        {
            if (run.PcLatency.Length == 0) return null;
            double[] valid = run.PcLatency.Where(x => !double.IsNaN(x) && x > 0.0).ToArray();
            if (valid.Length == 0 || (float)valid.Length < (float)run.PcLatency.Length * 0.4f || valid.Average() <= 0.0) return null;
        }
        double value = Runs.Average(r => r.PcLatency.Where(x => !double.IsNaN(x)).Average());
        return Math.Round(value, 1, MidpointRounding.AwayFromZero);
    }

    /// <summary>Latency points of the chart; frames without a value are NaN (gap in the line).</summary>
    public (double[] Time, double[] Latency) GetLatencyPoints()
        => (Runs.SelectMany(r => r.Time).ToArray(), Runs.SelectMany(r => r.PcLatency).ToArray());

    /// <summary>FPS averaged every 500 ms (CapFrameX "time interval average" filter), for the comparison lines.</summary>
    public (double[] Time, double[] Fps) GetAveragedFps()
    {
        (IList<double> x, IList<double> y) = GetFrames();
        const double interval = FrameStats.AverageWindowMs / 1000.0;
        var px = new List<double>();
        var py = new List<double>();
        double elapsed = 0.0, sum = 0.0, last = 0.0;
        int n = 0;
        for (int i = 0; i < x.Count; i++)
        {
            elapsed = x[i] - last;
            sum += y[i];
            n++;
            if (elapsed >= interval)
            {
                last += elapsed;
                px.Add(last);
                py.Add(1000.0 / (sum / (double)n));
                elapsed = 0.0;
                sum = 0.0;
                n = 0;
            }
        }
        if (n > 0)
        {
            last += elapsed;
            px.Add(last);
            py.Add(1000.0 / (sum / (double)n));
        }
        return (px.ToArray(), py.ToArray());
    }
}

/// <summary>Reads and writes the CapFrameX JSON format, so files open in both programs.</summary>
public static class SessionFile
{
    public static void Save(string path, Session session)
    {
        string temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write))
        using (var w = new JsonWriter(new StreamWriter(stream, new UTF8Encoding(false), 65536)))
        {
            SessionInfo info = session.Info;
            w.WriteStartObject();
            w.WriteString("Hash", Sha1(string.Join(",", session.Runs.Select(r => r.Hash).OrderBy(h => h))));
            w.WriteStartObject("Info");
            w.WriteString("AppVersion", "1.9.1.5"); // version of the CapFrameX method this file follows
            w.WriteString("Id", info.Id);
            w.WriteString("Processor", info.Processor);
            w.WriteString("GameName", info.GameName);
            w.WriteString("ProcessName", info.ProcessName);
            w.WriteString("CreationDate", info.CreationDate.ToString("o", CultureInfo.InvariantCulture));
            w.WriteString("Motherboard", info.Motherboard);
            w.WriteString("OS", info.Os);
            w.WriteString("SystemRam", info.SystemRam);
            w.WriteString("GPUDriverVersion", info.GpuDriver);
            w.WriteString("GPU", info.Gpu);
            w.WriteString("Comment", "ELEVED BENCH");
            w.WriteString("PresentationMode", info.PresentationMode);
            w.WriteString("ResolutionInfo", info.Resolution);
            w.WriteEndObject();
            w.WriteStartArray("Runs");
            foreach (RunData run in session.Runs)
            {
                int n = run.Frametime.Length;
                w.WriteStartObject();
                w.WriteString("Hash", run.Hash);
                w.WriteString("PresentMonRuntime", "");
                w.WriteStartObject("CaptureData");
                Doubles(w, "TimeInSeconds", run.Time);
                Doubles(w, "MsBetweenPresents", run.Frametime);
                Doubles(w, "MsInPresentAPI", run.InPresentApi);
                Doubles(w, "MsBetweenDisplayChange", run.DisplayChange);
                Doubles(w, "MsUntilRenderComplete", new double[n]);
                Doubles(w, "MsUntilDisplayed", run.UntilDisplayed);
                Doubles(w, "QPCTime", new double[n]);
                Ints(w, "PresentMode", run.PresentMode);
                Ints(w, "AllowsTearing", run.AllowsTearing);
                Ints(w, "SyncInterval", run.SyncInterval);
                w.WriteStartArray("Dropped");
                for (int i = 0; i < n; i++) w.WriteBooleanValue(false);
                w.WriteEndArray();
                w.WriteStartArray("FrameType");
                foreach (string s in run.FrameType) w.WriteStringValue(s);
                w.WriteEndArray();
                Doubles(w, "PcLatency", run.PcLatency);
                Doubles(w, "AnimationError", run.AnimationError);
                Doubles(w, "GpuActive", run.GpuActive);
                Doubles(w, "CpuActive", run.CpuActive);
                Ints(w, "LayerIndex", run.LayerIndex);
                w.WriteEndObject();
                w.WriteNull("SensorData");
                w.WriteStartObject("SensorData2");
                Sensor(w, "MeasureTime", run.Time.Length > 0 ? [run.Time[0], run.Time[^1]] : []);
                Sensor(w, "BetweenMeasureTime", run.Time.Length > 0 ? [0.0, run.Time[^1]] : []);
                w.WriteEndObject();
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        File.Move(temp, path, true);
    }

    private static void Sensor(JsonWriter w, string name, double[] values)
    {
        w.WriteStartObject(name);
        w.WriteString("Name", name);
        w.WriteString("Type", "Time");
        Doubles(w, "Values", values);
        w.WriteEndObject();
    }

    private static void Doubles(JsonWriter w, string name, double[] values)
    {
        w.WriteStartArray(name);
        foreach (double v in values)
        {
            if (double.IsFinite(v)) w.WriteNumberValue(v);
            else w.WriteStringValue(v.ToString(CultureInfo.InvariantCulture)); // "NaN", as Newtonsoft.Json does
        }
        w.WriteEndArray();
    }

    private static void Ints(JsonWriter w, string name, int[] values)
    {
        w.WriteStartArray(name);
        foreach (int v in values) w.WriteNumberValue(v);
        w.WriteEndArray();
    }

    /// <summary>Loads a capture. With infoOnly the frame data is skipped (fast, for the list).</summary>
    public static Session Load(string path, bool infoOnly = false)
    {
        byte[] bytes;
        if (infoOnly)
        {
            // "Info" sits at the start of the file: try the first block, fall back to the whole file.
            using var fs = File.OpenRead(path);
            bytes = new byte[(int)Math.Min(fs.Length, 16384)];
            for (int n = 0, got; n < bytes.Length; n += got) if ((got = fs.Read(bytes, n, bytes.Length - n)) == 0) break;
            try { return Parse(bytes, true); }
            catch (Exception e) when (e is JsonException or InvalidDataException) { }
        }
        bytes = File.ReadAllBytes(path);
        return Parse(bytes, infoOnly);
    }

    private static Session Parse(byte[] data, bool infoOnly)
    {
        var session = new Session();
        bool hasInfo = false;
        var r = new JsonReader(data);
        if (!r.Read() || r.Token != JsonToken.StartObject) throw new InvalidDataException("Not a capture file");
        while (r.Read() && r.Token == JsonToken.PropertyName)
        {
            if (r.Is("Info"))
            {
                ReadInfo(r, session.Info);
                hasInfo = true;
                if (infoOnly) return session;
            }
            else if (r.Is("Runs") && !infoOnly)
            {
                r.Read();
                while (r.Read() && r.Token == JsonToken.StartObject) session.Runs.Add(ReadRun(r));
            }
            else r.Skip();
        }
        if (!hasInfo) throw new InvalidDataException("Not a capture file");
        if (!infoOnly && (session.Runs.Count == 0 || session.Runs.All(x => x.Frametime.Length == 0))) throw new InvalidDataException("The capture has no frames");
        return session;
    }

    private static void ReadInfo(JsonReader r, SessionInfo info)
    {
        if (!r.Read() || r.Token != JsonToken.StartObject) throw new InvalidDataException("Incomplete data");
        while (true)
        {
            if (!r.Read()) throw new InvalidDataException("Incomplete data");
            if (r.Token != JsonToken.PropertyName) return;
            string key = r.GetString();
            if (!r.Read()) throw new InvalidDataException("Incomplete data");
            if (r.Token is JsonToken.StartObject or JsonToken.StartArray) { r.Skip(); continue; }
            string value = r.Token == JsonToken.String ? r.GetString() : "";
            switch (key)
            {
                case "Id": info.Id = value; break;
                case "Processor": info.Processor = value; break;
                case "GameName": info.GameName = value; break;
                case "ProcessName": info.ProcessName = value; break;
                case "Motherboard": info.Motherboard = value; break;
                case "OS": info.Os = value; break;
                case "SystemRam": info.SystemRam = value; break;
                case "GPUDriverVersion": info.GpuDriver = value; break;
                case "GPU": info.Gpu = value; break;
                case "PresentationMode": info.PresentationMode = value; break;
                case "ResolutionInfo": info.Resolution = value; break;
                case "CreationDate":
                    if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime d)) info.CreationDate = d;
                    break;
            }
        }
    }

    private static RunData ReadRun(JsonReader r)
    {
        var run = new RunData();
        while (r.Read() && r.Token == JsonToken.PropertyName)
        {
            if (!r.Is("CaptureData")) { r.Skip(); continue; }
            r.Read();
            if (r.Token != JsonToken.StartObject) continue;
            while (r.Read() && r.Token == JsonToken.PropertyName)
            {
                if (r.Is("TimeInSeconds")) run.Time = ReadDoubles(r);
                else if (r.Is("MsBetweenPresents")) run.Frametime = ReadDoubles(r);
                else if (r.Is("PcLatency")) run.PcLatency = ReadDoubles(r);
                else r.Skip();
            }
        }
        return run;
    }

    private static double[] ReadDoubles(JsonReader r)
    {
        r.Read();
        if (r.Token != JsonToken.StartArray) return [];
        var list = new List<double>(4096);
        while (r.Read() && r.Token != JsonToken.EndArray)
        {
            list.Add(r.Token == JsonToken.Number ? r.GetDouble()
                : r.Token == JsonToken.String && Num.TryParse(r.GetString(), out double v) ? v
                : double.NaN);
        }
        return list.ToArray();
    }

    public static string Sha1(string ascii)
        => Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.ASCII.GetBytes(ascii)));
}
