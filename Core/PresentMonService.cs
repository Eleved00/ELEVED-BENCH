using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace ElevedBench.Core;

/// <summary>
/// Runs PresentMon 2.6.0 with the CapFrameX arguments. The only difference is the ETW session name,
/// so the two programs can run side by side without stopping each other.
/// </summary>
public sealed class PresentMonService : IDisposable
{
    private const string ExeName = "PresentMon-2.6.0-x64.exe";
    private const string SessionName = "ElevedBench";
    private readonly nint _job = Native.CreateKillOnCloseJob();
    private Process? _process;
    private string? _folder;
    private FileStream? _lock;

    private const string FolderPrefix = "ElevedBench-";
    private static string Root => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    private string ExePath => Path.Combine(_folder!, ExeName);

    /// <summary>Raised on a background thread for every valid line (the header included).</summary>
    public event Action<string>? Line;
    /// <summary>Raised when PresentMon stops by itself, with its error text.</summary>
    public event Action<string>? Failed;

    public static string Arguments()
    {
        var args = new StringBuilder("--stop_existing_session --output_stdout --no_track_input --qpc_time_ms --set_circular_buffer_size 4096 --track_frame_type --track_app_timing --write_display_metadata --track_pc_latency");
        args.Append(" --session_name ").Append(SessionName);
        foreach (string name in ProcessNames.Ignored)
            if (!name.Contains(" ")) args.Append(" --exclude ").Append(name).Append(".exe");
        return args.ToString();
    }

    public void Start()
    {
        Extract();
        var errors = new StringBuilder();
        var process = new Process
        {
            StartInfo = new ProcessStartInfo(ExePath, Arguments())
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true
            },
            EnableRaisingEvents = true
        };
        process.OutputDataReceived += (_, e) => { if (IsValid(e.Data)) Line?.Invoke(e.Data!); };
        process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) lock (errors) errors.AppendLine(e.Data.Trim()); };
        process.Exited += (_, _) =>
        {
            if (!ReferenceEquals(_process, process)) return;
            process.WaitForExit();
            lock (errors) Failed?.Invoke(errors.ToString().Trim());
        };
        _process = process;
        process.Start();
        Native.AssignProcessToJobObject(_job, process.Handle);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
    }

    /// <summary>
    /// PresentMon travels inside ElevedBench.exe. It runs as administrator, so it is unpacked in a new folder
    /// that only administrators can write to, and the file stays locked against changes while it is in use.
    /// </summary>
    private void Extract()
    {
        if (_folder != null) return;
        foreach (string old in Directory.GetDirectories(Root, FolderPrefix + "*")) DeleteFolder(old); // left by a forced close
        var rules = new DirectorySecurity();
        rules.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (WellKnownSidType who in new[] { WellKnownSidType.BuiltinAdministratorsSid, WellKnownSidType.LocalSystemSid })
            rules.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(who, null), FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        string folder = Path.Combine(Root, FolderPrefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder, rules);
        string exe = Path.Combine(folder, ExeName);
        using (Stream source = Assembly.GetExecutingAssembly().GetManifestResourceStream("PresentMon.exe")!)
        using (FileStream target = File.Create(exe)) source.CopyTo(target);
        _lock = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read);
        _folder = folder;
    }

    private static void DeleteFolder(string folder)
    {
        try { Directory.Delete(folder, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // still in use: removed at the next start
    }

    private static int Commas(string line)
    {
        int n = 0;
        foreach (char c in line) if (c == ',') n++;
        return n;
    }

    private static bool IsValid(string? line)
        => !string.IsNullOrWhiteSpace(line)
           && Commas(line!) == CapturePipeline.ColumnCount - 1
           && !line!.StartsWith("<error>,", StringComparison.Ordinal);

    public void Dispose()
    {
        Stop();
        _lock?.Dispose();
        _lock = null;
        if (_folder != null) DeleteFolder(_folder);
        _folder = null;
    }

    private void Stop()
    {
        Process? process = _process;
        _process = null;
        if (process == null) return;
        try
        {
            if (process.HasExited) return;
            // Closes the ETW session cleanly, then PresentMon exits by itself.
            using Process? stop = Process.Start(new ProcessStartInfo(ExePath, "--terminate_existing_session --session_name " + SessionName) { UseShellExecute = false, CreateNoWindow = true });
            stop?.WaitForExit(3000);
            if (!process.WaitForExit(2000)) process.Kill();
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        finally { process.Dispose(); }
    }
}
