using System.IO;

namespace ElevedBench.Core;

public sealed class Settings
{
    public double Seconds { get; set; } = 20;   // CapFrameX default
    public int HotkeyVk { get; set; } = 0x7A;   // F11, CapFrameX default
    public string HotkeyName { get; set; } = "F11";
    public string LastGame { get; set; } = "";
    public string[]? BarMetrics { get; set; }   // comparison bars, names of Metric or "None"
    public double Width { get; set; }
    public double Height { get; set; }
    public bool Maximized { get; set; }

    public static Settings Load()
    {
        try { return Read(File.ReadAllBytes(Storage.SettingsPath)); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new Settings(); }
    }

    private static Settings Read(byte[] json)
    {
        var s = new Settings();
        var r = new JsonReader(json);
        if (!r.Read() || r.Token != JsonToken.StartObject) return s;
        while (r.Read() && r.Token == JsonToken.PropertyName)
        {
            string key = r.GetString();
            r.Read();
            switch (key, r.Token)
            {
                case ("Seconds", JsonToken.Number): s.Seconds = r.GetDouble(); break;
                case ("HotkeyVk", JsonToken.Number): s.HotkeyVk = (int)r.GetDouble(); break;
                case ("HotkeyName", JsonToken.String): s.HotkeyName = r.GetString(); break;
                case ("LastGame", JsonToken.String): s.LastGame = r.GetString(); break;
                case ("Width", JsonToken.Number): s.Width = r.GetDouble(); break;
                case ("Height", JsonToken.Number): s.Height = r.GetDouble(); break;
                case ("Maximized", JsonToken.True): s.Maximized = true; break;
                case ("BarMetrics", JsonToken.StartArray):
                    var names = new List<string>();
                    while (r.Read() && r.Token != JsonToken.EndArray) if (r.Token == JsonToken.String) names.Add(r.GetString()); else r.Skip();
                    s.BarMetrics = names.ToArray();
                    break;
                default: r.Skip(); break;
            }
        }
        return s;
    }

    private void Write(JsonWriter w)
    {
        w.WriteStartObject();
        w.WriteNumber("Seconds", Seconds);
        w.WriteNumber("HotkeyVk", HotkeyVk);
        w.WriteString("HotkeyName", HotkeyName);
        w.WriteString("LastGame", LastGame);
        if (BarMetrics != null)
        {
            w.WriteStartArray("BarMetrics");
            foreach (string m in BarMetrics) w.WriteStringValue(m);
            w.WriteEndArray();
        }
        w.WriteNumber("Width", Width);
        w.WriteNumber("Height", Height);
        w.WriteBoolean("Maximized", Maximized);
        w.WriteEndObject();
    }

    /// <summary>Returns the error text, or null when everything is on disk.</summary>
    public string? Save()
    {
        try
        {
            Directory.CreateDirectory(Storage.Folder);
            // Written aside and then swapped: a crash or a power cut cannot leave half a file.
            string temp = Storage.SettingsPath + ".tmp";
            using (var w = new JsonWriter(new StreamWriter(temp))) Write(w);
            File.Move(temp, Storage.SettingsPath, true);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return e.Message; }
    }
}

public static class Storage
{
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ELEVED BENCH");
    public static readonly string Captures = Path.Combine(Folder, "Captures");
    public static readonly string SettingsPath = Path.Combine(Folder, "settings.json");

    public static string NewCapturePath(string process)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) process = process.Replace(c, '_');
        string name = $"ELEVED-{process}-{DateTime.Now:yyyy-MM-ddTHHmmss}";
        string path = Path.Combine(Captures, name + ".json");
        for (int i = 2; File.Exists(path); i++) path = Path.Combine(Captures, $"{name}-{i}.json");
        return path;
    }
}
