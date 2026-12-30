using System.Runtime.InteropServices;
using System.Text;

namespace ElevedBench.Core;

internal static unsafe partial class Native
{
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct RAWINPUTDEVICE { public ushort UsagePage, Usage; public uint Flags; public nint Hwnd; }
    [StructLayout(LayoutKind.Sequential)] public struct RAWINPUTHEADER { public uint Type, Size; public nint Device, WParam; }
    [StructLayout(LayoutKind.Sequential)] public struct RAWKEYBOARD { public ushort MakeCode, Flags, Reserved, VKey; public uint Message, Extra; }
    [StructLayout(LayoutKind.Sequential)] public struct RAWINPUTKEY { public RAWINPUTHEADER Header; public RAWKEYBOARD Key; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool EnumDisplayDevicesW(string? device, uint index, ref DISPLAY_DEVICE info, uint flags);
    [DllImport("user32.dll")] public static extern bool RegisterRawInputDevices(RAWINPUTDEVICE* devices, uint count, uint size);
    [DllImport("user32.dll")] public static extern uint GetRawInputData(nint handle, uint command, void* data, ref uint size, uint headerSize);
    [DllImport("user32.dll")] public static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] public static extern bool EnumWindows(WindowCallback callback, nint param);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] public static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] public static extern bool GetClientRect(nint hwnd, out RECT rect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextW(nint hwnd, char* text, int max);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern nint OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] public static extern bool GetExitCodeProcess(nint process, out uint code);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageNameW(nint process, uint flags, char* name, ref uint size);
    [DllImport("kernel32.dll")] public static extern uint GetSystemFirmwareTable(uint provider, uint id, byte* buffer, uint size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern nint CreateJobObjectW(nint attributes, string? name);
    [DllImport("kernel32.dll")] public static extern bool SetInformationJobObject(nint job, int infoClass, void* info, uint size);
    [DllImport("kernel32.dll")] public static extern bool AssignProcessToJobObject(nint job, nint process);
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
    [DllImport("user32.dll")] public static extern nint GetWindowLongPtrW(nint hwnd, int index);
    [DllImport("user32.dll")] public static extern nint SetWindowLongPtrW(nint hwnd, int index, nint value);

    private const uint QueryLimited = 0x1000;

    public static bool IsAlive(uint pid)
    {
        nint h = OpenProcess(QueryLimited, false, pid);
        if (h == 0) return Marshal.GetLastWin32Error() == 5; // access denied: it exists, but is protected
        try { return !GetExitCodeProcess(h, out uint code) || code == 259; }
        finally { CloseHandle(h); }
    }

    public static string? ImagePath(uint pid)
    {
        nint h = OpenProcess(QueryLimited, false, pid);
        if (h == 0) return null;
        try
        {
            char* buffer = stackalloc char[1024];
            uint size = 1024;
            return QueryFullProcessImageNameW(h, 0, buffer, ref size) ? new string(buffer, 0, (int)size) : null;
        }
        finally { CloseHandle(h); }
    }

    private struct WindowSearch { public uint Pid; public nint Window; public long Area; public int W, H; }

    public delegate int WindowCallback(nint hwnd, nint param);

    private static int OnWindow(nint hwnd, nint param)
    {
        var s = (WindowSearch*)param;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == s->Pid && IsWindowVisible(hwnd) && !IsIconic(hwnd) && GetClientRect(hwnd, out RECT r))
        {
            long area = (long)r.Right * r.Bottom;
            if (area > s->Area) { s->Area = area; s->Window = hwnd; s->W = r.Right; s->H = r.Bottom; }
        }
        return 1;
    }

    /// <summary>Size in physical pixels of the largest visible window of a process.</summary>
    public static (int Width, int Height, string Title) MainWindow(uint pid)
    {
        var s = new WindowSearch { Pid = pid };
        EnumWindows(OnWindow, (nint)(&s));
        if (s.Window == 0) return (0, 0, "");
        char* text = stackalloc char[256];
        int n = GetWindowTextW(s.Window, text, 256);
        return (s.W, s.H, new string(text, 0, n));
    }

    public static uint ForegroundPid()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
        return pid;
    }

    /// <summary>Job that closes PresentMon together with this program, even after a crash.</summary>
    public static nint CreateKillOnCloseJob()
    {
        nint job = CreateJobObjectW(0, null);
        byte* info = stackalloc byte[144]; // JOBOBJECT_EXTENDED_LIMIT_INFORMATION (x64)
        for (int i = 0; i < 144; i++) info[i] = 0;
        *(uint*)(info + 16) = 0x2000; // LimitFlags = KILL_ON_JOB_CLOSE
        SetInformationJobObject(job, 9, info, 144);
        return job;
    }
}
