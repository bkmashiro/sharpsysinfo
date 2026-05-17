using System.Management;
using SysInfoHelper.Models;

namespace SysInfoHelper.Providers;

/// <summary>Physical network adapters and their IP configuration via WMI.</summary>
internal static class NetworkProvider
{
    public static InfoSection Build()
    {
        var s = new InfoSection { Name = "Network" };

        // Index -> configuration (joined on Win32_NetworkAdapter.Index).
        var cfg = new Dictionary<int, ManagementObject>();
        foreach (ManagementObject c in Wmi.All("Win32_NetworkAdapterConfiguration"))
            cfg[c.I32("Index")] = c;

        int n = 0;
        foreach (ManagementObject a in Wmi.Query(
            "SELECT * FROM Win32_NetworkAdapter WHERE PhysicalAdapter = TRUE"))
        {
            n++;
            string name = a.Str("NetConnectionID");
            var g = s.Group($"Adapter {n}: {(name.Length > 0 ? name : a.Str("Name"))}");
            g.Add("Description", a.Str("Name"));
            g.Add("Adapter type", a.Str("AdapterType"));
            g.Add("MAC address", a.Str("MACAddress"));
            ulong speed = a.U64("Speed");
            g.Add("Link speed", speed == 0 ? "—" : $"{speed / 1_000_000.0:0.#} Mbps");
            g.Add("Connection status", NetStatus(a.I32("NetConnectionStatus")));
            g.Add("PNP device ID", a.Str("PNPDeviceID"));

            if (cfg.TryGetValue(a.I32("Index"), out var c))
            {
                g.Add("DHCP enabled", c.Str("DHCPEnabled"));
                g.Add("DHCP server", c.Str("DHCPServer"));
                g.Add("IP address", Join(c, "IPAddress"));
                g.Add("Subnet mask", Join(c, "IPSubnet"));
                g.Add("Default gateway", Join(c, "DefaultIPGateway"));
                g.Add("DNS servers", Join(c, "DNSServerSearchOrder"));
            }
        }
        if (n == 0) s.Add("Adapters", "No physical network adapters detected");
        return s;
    }

    private static string Join(ManagementObject mo, string prop)
    {
        try
        {
            if (mo[prop] is string[] arr && arr.Length > 0)
                return string.Join(", ", arr);
        }
        catch { /* property absent */ }
        return "—";
    }

    private static string NetStatus(int v) => v switch
    {
        0 => "Disconnected",
        1 => "Connecting",
        2 => "Connected",
        3 => "Disconnecting",
        4 => "Hardware not present",
        5 => "Hardware disabled",
        6 => "Hardware malfunction",
        7 => "Media disconnected",
        8 => "Authenticating",
        9 => "Authentication succeeded",
        10 => "Authentication failed",
        11 => "Invalid address",
        12 => "Credentials required",
        _ => $"Status {v}",
    };
}
