using System.Management;
using SysInfoHelper.Models;

namespace SysInfoHelper.Providers;

/// <summary>Display adapters and monitors via WMI.</summary>
internal static class GpuProvider
{
    public static InfoSection Build()
    {
        var s = new InfoSection { Name = "GPU" };

        int n = 0;
        foreach (ManagementObject mo in Wmi.All("Win32_VideoController"))
        {
            n++;
            var g = s.Group($"Adapter {n}: {mo.Str("Name")}");
            g.Add("Video processor", mo.Str("VideoProcessor"));
            g.Add("Adapter RAM", Format.Bytes(mo.U64("AdapterRAM")));
            g.Add("Driver version", mo.Str("DriverVersion"));
            g.Add("Driver date", WmiDate(mo.Str("DriverDate")));
            g.Add("Video mode", mo.Str("VideoModeDescription"));
            g.Add("Current resolution",
                $"{mo.I32("CurrentHorizontalResolution")} x {mo.I32("CurrentVerticalResolution")} @ {mo.I32("CurrentRefreshRate")} Hz");
            g.Add("Bits per pixel", mo.I32("CurrentBitsPerPixel"));
            g.Add("PNP device ID", mo.Str("PNPDeviceID"));
            g.Add("Status", mo.Str("Status"));
        }
        if (n == 0) s.Add("Adapters", "None detected");

        int m = 0;
        foreach (ManagementObject mo in Wmi.All("Win32_DesktopMonitor"))
        {
            m++;
            var g = s.Group($"Monitor {m}: {mo.Str("Name")}");
            g.Add("Manufacturer", mo.Str("MonitorManufacturer"));
            g.Add("Screen width", mo.I32("ScreenWidth"));
            g.Add("Screen height", mo.I32("ScreenHeight"));
            g.Add("PNP device ID", mo.Str("PNPDeviceID"));
        }

        return s;
    }

    private static string WmiDate(string wmi)
    {
        if (wmi.Length >= 8 && DateTime.TryParseExact(wmi[..8], "yyyyMMdd",
                null, System.Globalization.DateTimeStyles.None, out var d))
            return d.ToString("yyyy-MM-dd");
        return wmi;
    }
}
