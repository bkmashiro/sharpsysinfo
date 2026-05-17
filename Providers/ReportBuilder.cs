using SysInfoHelper.Models;

namespace SysInfoHelper.Providers;

/// <summary>Assembles the full system snapshot from every provider.</summary>
internal static class ReportBuilder
{
    public static SystemReport Build(SensorProvider sensors)
    {
        var r = new SystemReport();

        r.Sections.Add(Safe("Operating System", OsProvider.Build));
        r.Sections.Add(Safe("CPU", CpuProvider.Build));
        r.Sections.Add(Safe("Memory", MemoryProvider.Build));
        r.Sections.Add(Safe("Motherboard", MotherboardProvider.Build));
        r.Sections.Add(Safe("GPU", GpuProvider.Build));
        r.Sections.Add(Safe("Network", NetworkProvider.Build));
        r.Sections.Add(Safe("Battery", BatteryProvider.Build));

        try { r.Disks.AddRange(StorageProvider.Build(sensors)); }
        catch (Exception ex) { r.Disks.Add(new DiskInfo { Name = "Storage error", Health = ex.Message }); }

        try { r.Sensors.AddRange(sensors.Poll()); } catch { /* sensors optional */ }

        return r;
    }

    private static InfoSection Safe(string name, Func<InfoSection> f)
    {
        try { return f(); }
        catch (Exception ex)
        {
            var s = new InfoSection { Name = name };
            s.Add("Error", ex.Message);
            return s;
        }
    }

    public static string ToPlainText(SystemReport r)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"SysInfo Helper report — {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine(new string('=', 60));

        foreach (var sec in r.Sections)
        {
            sb.AppendLine().AppendLine($"## {sec.Name}");
            foreach (var it in sec.Items) sb.AppendLine($"  {it.Label,-32}: {it.Value}");
            foreach (var g in sec.Groups)
            {
                sb.AppendLine($"  [{g.Title}]");
                foreach (var it in g.Items) sb.AppendLine($"    {it.Label,-30}: {it.Value}");
            }
        }

        sb.AppendLine().AppendLine("## Storage");
        foreach (var d in r.Disks)
        {
            sb.AppendLine($"  {d.Name}");
            sb.AppendLine($"    Model {d.Model} | FW {d.Firmware} | {d.BusType} | {d.Size}");
            sb.AppendLine($"    Health {d.Health} | Temp {d.Temperature}");
            foreach (var v in d.Volumes)
                sb.AppendLine($"    vol {v.Label,-22}: {v.Value}");
            foreach (var a in d.Smart)
                sb.AppendLine($"    [{a.Id,3}] {a.Name,-30} cur={a.Current,-4} worst={a.Worst,-4} thr={a.Threshold,-4} raw={a.RawValue} {a.Status}");
        }

        sb.AppendLine().AppendLine("## Sensors");
        foreach (var grp in r.Sensors.GroupBy(s => s.Hardware))
        {
            sb.AppendLine($"  {grp.Key}");
            foreach (var s in grp) sb.AppendLine($"    {s.Kind,-12} {s.Name,-28}: {s.Value}");
        }
        return sb.ToString();
    }
}
