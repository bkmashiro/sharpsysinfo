using System.Management;
using SysInfoHelper.Models;
using SysInfoHelper.Native;

namespace SysInfoHelper.Providers;

/// <summary>Operating system, runtime and network identity.</summary>
internal static class OsProvider
{
    public static InfoSection Build()
    {
        var s = new InfoSection { Name = "Operating System" };

        foreach (ManagementObject mo in Wmi.All("Win32_OperatingSystem"))
        {
            s.Add("Caption", mo.Str("Caption"));
            s.Add("Version", mo.Str("Version"));
            s.Add("Build number", mo.Str("BuildNumber"));
            s.Add("Architecture", mo.Str("OSArchitecture"));
            s.Add("Install date", WmiDate(mo.Str("InstallDate")));
            s.Add("Last boot", WmiDate(mo.Str("LastBootUpTime"), true));
            s.Add("Registered user", mo.Str("RegisteredUser"));
            s.Add("System directory", mo.Str("SystemDirectory"));
            break;
        }

        var si = new NativeMethods.SYSTEM_INFO();
        NativeMethods.GetNativeSystemInfo(ref si);
        s.Add("Processor architecture", NativeMethods.ArchName(si.wProcessorArchitecture));
        s.Add("Page size", $"{si.dwPageSize:N0} bytes");

        var g = s.Group("Runtime / Environment");
        g.Add("Machine name", Environment.MachineName);
        g.Add("User", Environment.UserName);
        g.Add("Domain", Environment.UserDomainName);
        g.Add("Elevated", IsElevated());
        g.Add(".NET runtime", Environment.Version.ToString());
        g.Add("OS (Environment)", Environment.OSVersion.VersionString);
        g.Add("System uptime", TimeSpan.FromMilliseconds(Environment.TickCount64).ToString(@"d\.hh\:mm\:ss"));
        g.Add("CLR 64-bit", Environment.Is64BitProcess);

        return s;
    }

    private static bool IsElevated()
    {
        try
        {
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(id)
                .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    private static string WmiDate(string wmi, bool withTime = false)
    {
        if (wmi.Length >= 14 && DateTime.TryParseExact(wmi[..14], "yyyyMMddHHmmss",
                null, System.Globalization.DateTimeStyles.None, out var d))
            return d.ToString(withTime ? "yyyy-MM-dd HH:mm:ss" : "yyyy-MM-dd");
        return wmi;
    }
}
