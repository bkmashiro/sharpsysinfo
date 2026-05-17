using System.Management;
using SysInfoHelper.Models;
using SysInfoHelper.Native;

namespace SysInfoHelper.Providers;

/// <summary>Physical memory totals (GlobalMemoryStatusEx) plus per-DIMM SPD-ish data (WMI).</summary>
internal static class MemoryProvider
{
    public static InfoSection Build()
    {
        var s = new InfoSection { Name = "Memory" };

        var mem = new NativeMethods.MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>() };
        if (NativeMethods.GlobalMemoryStatusEx(ref mem))
        {
            s.Add("Total physical", Format.Bytes(mem.ullTotalPhys));
            s.Add("Available physical", Format.Bytes(mem.ullAvailPhys));
            s.Add("In use", $"{mem.dwMemoryLoad}%");
            s.Add("Total page file", Format.Bytes(mem.ullTotalPageFile));
            s.Add("Available page file", Format.Bytes(mem.ullAvailPageFile));
            s.Add("Total virtual", Format.Bytes(mem.ullTotalVirtual));
            s.Add("Available virtual", Format.Bytes(mem.ullAvailVirtual));
        }

        int slots = 0, used = 0;
        foreach (ManagementObject mo in Wmi.All("Win32_PhysicalMemoryArray"))
        {
            slots = mo.I32("MemoryDevices");
            s.Add("Memory slots", slots);
            s.Add("Max capacity", Format.Bytes(mo.U64("MaxCapacity") * 1024));
        }

        foreach (ManagementObject mo in Wmi.All("Win32_PhysicalMemory"))
        {
            used++;
            var g = s.Group($"DIMM {used}: {mo.Str("DeviceLocator")}");
            g.Add("Capacity", Format.Bytes(mo.U64("Capacity")));
            g.Add("Manufacturer", mo.Str("Manufacturer"));
            g.Add("Part number", mo.Str("PartNumber"));
            g.Add("Serial number", mo.Str("SerialNumber"));
            g.Add("Configured speed", $"{mo.I32("ConfiguredClockSpeed")} MT/s");
            g.Add("Rated speed", $"{mo.I32("Speed")} MT/s");
            g.Add("Configured voltage", $"{mo.I32("ConfiguredVoltage")} mV");
            int ff = mo.I32("FormFactor");
            g.Add("Form factor", FormFactor(ff));
            g.Add("Mounting", Mounting(ff));
            g.Add("Memory type", MemType(mo.I32("SMBIOSMemoryType")));
            g.Add("Data width", $"{mo.I32("DataWidth")}-bit");
            g.Add("Bank", mo.Str("BankLabel"));
        }
        if (slots > 0) s.Add("Slots populated", $"{used} / {slots}");

        return s;
    }

    private static string FormFactor(int v) => v switch
    {
        8 => "DIMM", 9 => "SIMM", 11 => "Row of chips", 12 => "SODIMM",
        13 => "RIMM", 0 => "Unknown", _ => $"Other ({v})"
    };

    // Socketed modules (DIMM/SODIMM/RIMM) are user-removable; "Row of chips"
    // and unknown form factors are almost always soldered-down (LPDDR).
    private static string Mounting(int v) => v switch
    {
        8 or 9 or 12 or 13 => "Socketed (removable)",
        11 => "Soldered — row of chips (non-removable)",
        _ => "Likely soldered / onboard (non-removable)",
    };

    private static string MemType(int v) => v switch
    {
        20 => "DDR", 21 => "DDR2", 24 => "DDR3", 26 => "DDR4", 34 => "DDR5",
        _ => v == 0 ? "Unknown" : $"Type {v}"
    };
}
