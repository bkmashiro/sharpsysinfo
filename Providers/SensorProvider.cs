using LibreHardwareMonitor.Hardware;
using SysInfoHelper.Models;

namespace SysInfoHelper.Providers;

/// <summary>
/// Live sensors (temps, fans, voltages, clocks, load, power) via LibreHardwareMonitorLib.
/// One instance is kept open for the app lifetime and polled on a timer.
/// </summary>
internal sealed class SensorProvider : IDisposable
{
    private readonly Computer _computer;
    private bool _opened;

    public SensorProvider()
    {
        _computer = new Computer
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsMemoryEnabled = true,
            IsMotherboardEnabled = true,
            IsStorageEnabled = true,
            IsControllerEnabled = true,
            IsNetworkEnabled = true,
            IsBatteryEnabled = true,
            IsPsuEnabled = true,
        };
    }

    public string? OpenError { get; private set; }

    public void EnsureOpen()
    {
        if (_opened) return;
        try
        {
            _computer.Open();
            _opened = true;
        }
        catch (Exception ex)
        {
            OpenError = ex.Message;
        }
    }

    /// <summary>Refresh and flatten every sensor to a display list.</summary>
    public List<SensorReading> Poll()
    {
        var list = new List<SensorReading>();
        if (!_opened) return list;

        foreach (var hw in _computer.Hardware)
        {
            Visit(hw, list);
            foreach (var sub in hw.SubHardware)
                Visit(sub, list, hw.Name);
        }
        return list;
    }

    /// <summary>Map of storage hardware name -&gt; temperature string, for the Storage tab.</summary>
    public Dictionary<string, string> StorageTemperatures()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!_opened) return map;

        foreach (var hw in _computer.Hardware.Where(h => h.HardwareType == HardwareType.Storage))
        {
            hw.Update();
            var t = hw.Sensors.FirstOrDefault(s =>
                s.SensorType == SensorType.Temperature && s.Value is > 0);
            if (t?.Value is float v)
                map[hw.Name] = $"{v:0.#} °C";
        }
        return map;
    }

    private static void Visit(IHardware hw, List<SensorReading> list, string? parent = null)
    {
        try { hw.Update(); } catch { /* a flaky sensor must not kill the poll */ }

        string hwName = parent is null ? hw.Name : $"{parent} / {hw.Name}";
        foreach (var s in hw.Sensors.OrderBy(s => s.SensorType).ThenBy(s => s.Name))
        {
            if (s.Value is not float val) continue;
            list.Add(new SensorReading
            {
                Hardware = $"{hwName}  [{hw.HardwareType}]",
                Name = s.Name,
                Kind = s.SensorType.ToString(),
                Value = FormatSensor(s.SensorType, val),
            });
        }
    }

    private static string FormatSensor(SensorType type, float v) => type switch
    {
        SensorType.Temperature => $"{v:0.#} °C",
        SensorType.Fan => $"{v:0} RPM",
        SensorType.Voltage => $"{v:0.###} V",
        SensorType.Current => $"{v:0.###} A",
        SensorType.Power => $"{v:0.#} W",
        SensorType.Clock => $"{v:0.#} MHz",
        SensorType.Load => $"{v:0.#} %",
        SensorType.Level => $"{v:0.#} %",
        SensorType.Control => $"{v:0.#} %",
        SensorType.Data => $"{v:0.##} GB",
        SensorType.SmallData => $"{v:0.##} MB",
        SensorType.Throughput => v >= 1 << 20 ? $"{v / (1 << 20):0.##} MB/s" : $"{v / 1024:0.##} KB/s",
        SensorType.Frequency => $"{v:0.#} Hz",
        SensorType.Flow => $"{v:0.#} L/h",
        SensorType.Energy => $"{v:0.#} mWh",
        SensorType.Noise => $"{v:0.#} dBA",
        SensorType.TimeSpan => TimeSpan.FromSeconds(v).ToString(@"d\.hh\:mm\:ss"),
        _ => v.ToString("0.###"),
    };

    public void Dispose()
    {
        try { if (_opened) _computer.Close(); } catch { /* ignore */ }
    }
}
