using System.Management;
using SysInfoHelper.Models;

namespace SysInfoHelper.Providers;

/// <summary>Mainboard, BIOS/UEFI and system chassis identity via WMI/SMBIOS.</summary>
internal static class MotherboardProvider
{
    public static InfoSection Build()
    {
        var s = new InfoSection { Name = "Motherboard" };

        foreach (ManagementObject mo in Wmi.All("Win32_BaseBoard"))
        {
            s.Add("Manufacturer", mo.Str("Manufacturer"));
            s.Add("Product", mo.Str("Product"));
            s.Add("Version", mo.Str("Version"));
            s.Add("Serial number", mo.Str("SerialNumber"));
            break;
        }

        foreach (ManagementObject mo in Wmi.All("Win32_BIOS"))
        {
            var g = s.Group("BIOS / UEFI");
            g.Add("Vendor", mo.Str("Manufacturer"));
            g.Add("Version", mo.Str("SMBIOSBIOSVersion"));
            g.Add("Release date", WmiDate(mo.Str("ReleaseDate")));
            g.Add("SMBIOS version", $"{mo.I32("SMBIOSMajorVersion")}.{mo.I32("SMBIOSMinorVersion")}");
            g.Add("Primary BIOS", mo.Str("PrimaryBIOS"));
            break;
        }

        foreach (ManagementObject mo in Wmi.All("Win32_ComputerSystem"))
        {
            var g = s.Group("System");
            g.Add("Manufacturer", mo.Str("Manufacturer"));
            g.Add("Model", mo.Str("Model"));
            g.Add("System type", mo.Str("SystemType"));
            g.Add("Total RAM", Format.Bytes(mo.U64("TotalPhysicalMemory")));
            break;
        }

        foreach (ManagementObject mo in Wmi.All("Win32_SystemEnclosure"))
        {
            var g = s.Group("Chassis");
            g.Add("Manufacturer", mo.Str("Manufacturer"));
            g.Add("Serial number", mo.Str("SerialNumber"));
            g.Add("Asset tag", mo.Str("SMBIOSAssetTag"));
            break;
        }

        return s;
    }

    private static string WmiDate(string wmi)
    {
        // WMI CIM_DATETIME: yyyymmddHHMMSS.ffffff+UTC
        if (wmi.Length >= 8 && DateTime.TryParseExact(wmi[..8], "yyyyMMdd",
                null, System.Globalization.DateTimeStyles.None, out var d))
            return d.ToString("yyyy-MM-dd");
        return wmi;
    }
}
