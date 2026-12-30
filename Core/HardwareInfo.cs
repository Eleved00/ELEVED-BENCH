using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ElevedBench.Core;

/// <summary>CPU, GPU, RAM and motherboard names, read from the registry and SMBIOS (no WMI, no driver).</summary>
public sealed class HardwareInfo
{
    private static readonly Lazy<HardwareInfo> Lazy = new(() => new HardwareInfo());
    public static HardwareInfo Current => Lazy.Value;

    public string Cpu { get; }
    public string Gpu { get; }
    public string GpuDriver { get; }
    public string Ram { get; }
    public string Motherboard { get; }
    public string Os { get; }

    private HardwareInfo()
    {
        Cpu = Safe(() => CleanCpu(Reg(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString")));
        (Gpu, GpuDriver) = ReadGpu();
        Ram = Safe(ReadRam);
        Motherboard = Safe(() => Board(Reg(@"HARDWARE\DESCRIPTION\System\BIOS", "BaseBoardManufacturer"), Reg(@"HARDWARE\DESCRIPTION\System\BIOS", "BaseBoardProduct")));
        Os = Safe(() =>
        {
            const string key = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
            string build = Reg(key, "CurrentBuildNumber"), name = Reg(key, "ProductName");
            if (int.TryParse(build, out int b) && b >= 22000) name = name.Replace("Windows 10", "Windows 11");
            return $"Microsoft {name} Build {build}";
        });
    }

    private static string Safe(Func<string> read)
    {
        try { return read() is { Length: > 0 } s ? s : "Unknown"; }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException) { return "Unknown"; }
    }

    private static string Reg(string key, string value)
    {
        using RegistryKey? k = Registry.LocalMachine.OpenSubKey(key);
        return (k?.GetValue(value) as string)?.Trim() ?? "";
    }

    private static string CleanCpu(string name)
    {
        name = Regex.Replace(name, @"\((R|TM)\)|™|®", "", RegexOptions.IgnoreCase);
        name = Regex.Replace(name, @"\s+\d+(st|nd|rd|th) Gen(?=\s)|^\d+(st|nd|rd|th) Gen\s+", " ");
        name = Regex.Replace(name, @"\s+(\w+-Core|\d+-Core)?\s*Processor\b|\s+CPU\b|\s*@.*$|\s+with Radeon.*$", "", RegexOptions.IgnoreCase);
        return Regex.Replace(name, @"\s+", " ").Trim();
    }

    private static (string Name, string Driver) ReadGpu()
    {
        string name = "", driver = "";
        long best = -1;
        var d = new Native.DISPLAY_DEVICE { cb = System.Runtime.InteropServices.Marshal.SizeOf<Native.DISPLAY_DEVICE>() };
        for (uint i = 0; Native.EnumDisplayDevicesW(null, i, ref d, 0); i++)
        {
            if (!d.DeviceID.StartsWith("PCI", StringComparison.OrdinalIgnoreCase)) continue; // virtual displays
            long memory = 0;
            string version = "";
            const string prefix = @"\Registry\Machine\";
            if (d.DeviceKey.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using RegistryKey? k = Registry.LocalMachine.OpenSubKey(d.DeviceKey[prefix.Length..]);
                    if (k?.GetValue("HardwareInformation.qwMemorySize") is long m) memory = m;
                    version = k?.GetValue("DriverVersion") as string ?? "";
                }
                catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException) { }
            }
            // With integrated + dedicated graphics, the one with more memory runs the games.
            if (memory > best) { best = memory; name = d.DeviceString.Trim(); driver = version; }
        }
        return (name.Length > 0 ? name : "Unknown", driver);
    }

    /// <summary>Same text as CapFrameX, for example "32GB (2x16GB) 6000MT/s".</summary>
    private static unsafe string ReadRam()
    {
        const uint RSMB = 0x52534D42;
        uint size = Native.GetSystemFirmwareTable(RSMB, 0, null, 0);
        if (size == 0) return "";
        byte[] raw = new byte[size];
        fixed (byte* p = raw) Native.GetSystemFirmwareTable(RSMB, 0, p, size);
        int start = 8; // start of the current SMBIOS structure
        var modules = new List<(long Gb, int Count)>();
        long totalMb = 0;
        int speed = 0;
        while (raw.Length - start >= 4)
        {
            int type = raw[start], length = raw[start + 1];
            if (length < 4 || length > raw.Length - start || type == 127) break;
            if (type == 17 && length >= 0x0E)
            {
                long mb = BitConverter.ToUInt16(raw, start + 0x0C);
                if (mb == 0x7FFF && length >= 0x20) mb = BitConverter.ToUInt32(raw, start + 0x1C) & 0x7FFFFFFF;
                else if (mb == 0xFFFF) mb = 0;
                else if ((mb & 0x8000) != 0) mb = (mb & 0x7FFF) / 1024;
                if (mb > 0)
                {
                    totalMb += mb;
                    long gb = mb / 1024;
                    int at = modules.FindIndex(m => m.Gb == gb);
                    if (at >= 0) modules[at] = (gb, modules[at].Count + 1); else modules.Add((gb, 1));
                    if (length >= 0x22)
                    {
                        int v = BitConverter.ToUInt16(raw, start + 0x20);
                        if (v == 0xFFFF && length >= 0x5C) v = (int)BitConverter.ToUInt32(raw, start + 0x58);
                        if (v > 0) speed = v;
                    }
                }
            }
            int end = start + length;
            while (end + 1 < raw.Length && (raw[end] != 0 || raw[end + 1] != 0)) end++;
            if (end + 2 > raw.Length) break;
            start = end + 2;
        }
        if (modules.Count == 0) return "";
        string text = $"{totalMb / 1024}GB ({string.Join("+", modules.Select(m => $"{m.Count}x{m.Gb}GB"))})";
        return speed > 0 ? $"{text} {speed}MT/s" : text;
    }

    private static readonly (string Prefix, string Brand)[] Brands =
    [
        ("ASUSTeK", "ASUS"), ("ASUS", "ASUS"), ("Micro-Star", "MSI"), ("MICROSTAR", "MSI"), ("MSI", "MSI"),
        ("Giga-Byte", "Gigabyte"), ("Gigabyte", "Gigabyte"), ("ASRock", "ASRock"), ("Biostar", "Biostar"), ("EVGA", "EVGA"),
        ("Hewlett", "HP"), ("HP", "HP"), ("Dell", "Dell"), ("Lenovo", "Lenovo"), ("Acer", "Acer"), ("Intel", "Intel"),
        ("Colorful", "Colorful"), ("Maxsun", "Maxsun"), ("NZXT", "NZXT"), ("Alienware", "Alienware"), ("Razer", "Razer")
    ];

    private static string Board(string manufacturer, string product)
    {
        string brand = Brands.FirstOrDefault(b => manufacturer.StartsWith(b.Prefix, StringComparison.OrdinalIgnoreCase)).Brand ?? manufacturer;
        if (product.Length == 0) return brand;
        return brand.Length == 0 || product.StartsWith(brand, StringComparison.OrdinalIgnoreCase) ? product : $"{brand} {product}";
    }
}
