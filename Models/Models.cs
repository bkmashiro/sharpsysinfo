namespace SysInfoHelper.Models;

/// <summary>A single label/value fact shown in a grid row.</summary>
public sealed record InfoItem(string Label, string Value);

/// <summary>A named sub-group of facts (e.g. one DIMM, one logical processor).</summary>
public sealed class InfoGroup
{
    public required string Title { get; init; }
    public List<InfoItem> Items { get; } = new();

    public void Add(string label, object? value) =>
        Items.Add(new InfoItem(label, Format.Value(value)));
}

/// <summary>One tab's worth of information: top-level facts plus optional groups.</summary>
public sealed class InfoSection
{
    public required string Name { get; init; }
    public List<InfoItem> Items { get; } = new();
    public List<InfoGroup> Groups { get; } = new();

    public void Add(string label, object? value) =>
        Items.Add(new InfoItem(label, Format.Value(value)));

    public InfoGroup Group(string title)
    {
        var g = new InfoGroup { Title = title };
        Groups.Add(g);
        return g;
    }
}

/// <summary>One row of a disk's SMART attribute table.</summary>
public sealed record SmartAttribute(
    string Id,
    string Name,
    string Current,
    string Worst,
    string Threshold,
    string RawValue,
    string Status);

/// <summary>A physical drive with identity, health and SMART attributes.</summary>
public sealed class DiskInfo
{
    public required string Name { get; init; }
    public string Model { get; set; } = "";
    public string Serial { get; set; } = "";
    public string Firmware { get; set; } = "";
    public string BusType { get; set; } = "";
    public string MediaType { get; set; } = "";
    public string Size { get; set; } = "";
    public string Health { get; set; } = "Unknown";
    public string Temperature { get; set; } = "—";
    public List<InfoItem> Extra { get; } = new();
    public List<InfoItem> Volumes { get; } = new();
    public List<SmartAttribute> Smart { get; } = new();
}

/// <summary>A live sensor value grouped under its hardware component.</summary>
public sealed class SensorReading : System.ComponentModel.INotifyPropertyChanged
{
    public required string Hardware { get; init; }
    public required string Name { get; init; }
    public required string Kind { get; init; } // Temperature, Fan, Voltage, Clock, Load, Power...

    private string _value = "—";
    public string Value
    {
        get => _value;
        set
        {
            if (_value == value) return;
            _value = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Value)));
        }
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>The full snapshot returned by the providers.</summary>
public sealed class SystemReport
{
    public List<InfoSection> Sections { get; } = new();
    public List<DiskInfo> Disks { get; } = new();
    public List<SensorReading> Sensors { get; } = new();
}

/// <summary>Shared value formatting helpers.</summary>
public static class Format
{
    public static string Value(object? v) => v switch
    {
        null => "—",
        string s => string.IsNullOrWhiteSpace(s) ? "—" : s.Trim(),
        bool b => b ? "Yes" : "No",
        _ => v.ToString() ?? "—"
    };

    public static string Bytes(ulong bytes)
    {
        if (bytes == 0) return "—";
        string[] u = { "B", "KB", "MB", "GB", "TB", "PB" };
        double d = bytes;
        int i = 0;
        while (d >= 1024 && i < u.Length - 1) { d /= 1024; i++; }
        return $"{d:0.##} {u[i]} ({bytes:N0} bytes)";
    }

    public static string Mhz(double mhz) => mhz <= 0 ? "—" : $"{mhz:0.#} MHz";
}
