using System.Diagnostics;
using System.IO;
using System.Reflection;

namespace ElevedBench.Core;

/// <summary>CapFrameX process list: programs to ignore and display names of known games.</summary>
public static class ProcessNames
{
    private static readonly Dictionary<string, (bool Ignored, string Display)> Known = Read();

    public static IEnumerable<string> Ignored => Known.Where(k => k.Value.Ignored).Select(k => k.Key).OrderBy(k => k);

    public static bool IsIgnored(string process) => Known.TryGetValue(process, out var e) && e.Ignored;

    private static Dictionary<string, (bool, string)> Read()
    {
        var map = new Dictionary<string, (bool, string)>(1024, StringComparer.OrdinalIgnoreCase);
        using var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("processes.txt")!);
        while (reader.ReadLine() is { } line)
        {
            string[] p = line.Split('\t');
            if (p.Length == 3) map.TryAdd(p[0], (p[1] == "1", p[2]));
        }
        map["ElevedBench"] = (true, "");
        return map;
    }

    public static string GameName(string process, uint pid)
    {
        if (Known.TryGetValue(process, out var entry) && entry.Display.Length > 0) return entry.Display;
        try
        {
            string? path = Native.ImagePath(pid);
            string? description = path != null ? FileVersionInfo.GetVersionInfo(path).FileDescription?.TrimEnd() : null;
            if (description is { Length: > 0 }) return description;
            string title = Native.MainWindow(pid).Title.TrimEnd();
            if (title.Length > 0) return title;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return process;
    }
}
