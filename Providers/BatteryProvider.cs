using System.Management;
using SysInfoHelper.Models;

namespace SysInfoHelper.Providers;

/// <summary>
/// Battery presence, charge, chemistry and wear. Win32_Battery gives the
/// friendly status; the root\wmi Battery* classes give design vs full-charge
/// capacity (wear) and cycle count. Empty section on desktops.
/// </summary>
internal static class BatteryProvider
{
    public static InfoSection Build()
    {
        var s = new InfoSection { Name = "Battery" };

        int n = 0;
        foreach (ManagementObject b in Wmi.All("Win32_Battery"))
        {
            n++;
            var g = s.Group($"Battery {n}: {b.Str("Name")}");
            g.Add("Charge remaining", $"{b.I32("EstimatedChargeRemaining")} %");
            g.Add("Status", BattStatus(b.I32("BatteryStatus")));
            g.Add("Chemistry", Chemistry(b.I32("Chemistry")));
            int rt = b.I32("EstimatedRunTime");
            g.Add("Estimated runtime", rt is > 0 and < 71582788 ? $"{rt} min" : "—");
            g.Add("Design voltage", $"{b.U64("DesignVoltage")} mV");
            g.Add("Device ID", b.Str("DeviceID"));

            // Wear from root\wmi (mWh).
            ulong designed = 0, full = 0;
            foreach (ManagementObject sd in Wmi.All("BatteryStaticData", @"root\wmi"))
                { designed = sd.U64("DesignedCapacity"); break; }
            foreach (ManagementObject fc in Wmi.All("BatteryFullChargedCapacity", @"root\wmi"))
                { full = fc.U64("FullChargedCapacity"); break; }
            if (designed > 0)
            {
                g.Add("Design capacity", $"{designed:N0} mWh");
                if (full > 0)
                {
                    g.Add("Full-charge capacity", $"{full:N0} mWh");
                    double wear = 100.0 * (1.0 - (double)full / designed);
                    g.Add("Battery wear", $"{Math.Max(0, wear):0.#} %  (health {100 - Math.Max(0, wear):0.#} %)");
                }
            }
            foreach (ManagementObject cc in Wmi.All("BatteryCycleCount", @"root\wmi"))
            {
                int cycles = cc.I32("CycleCount");
                if (cycles > 0) g.Add("Cycle count", cycles);
                break;
            }
        }

        if (n == 0) s.Add("Battery", "No battery present (desktop / no battery reported)");
        return s;
    }

    private static string BattStatus(int v) => v switch
    {
        1 => "Discharging", 2 => "On AC", 3 => "Fully charged", 4 => "Low",
        5 => "Critical", 6 => "Charging", 7 => "Charging (high)",
        8 => "Charging (low)", 9 => "Charging (critical)", 11 => "Partially charged",
        _ => $"Status {v}",
    };

    private static string Chemistry(int v) => v switch
    {
        3 => "Lead Acid", 4 => "Nickel Cadmium", 5 => "Nickel Metal Hydride",
        6 => "Lithium-ion", 7 => "Zinc Air", 8 => "Lithium Polymer",
        1 => "Other", _ => "Unknown",
    };
}
