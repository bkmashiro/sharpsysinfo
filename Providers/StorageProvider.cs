using System.Management;
using System.Text.RegularExpressions;
using SysInfoHelper.Models;

namespace SysInfoHelper.Providers;

/// <summary>
/// Physical drives via WMI, with a CrystalDiskInfo-style SMART attribute table parsed
/// from the root\wmi MSStorageDriver_* classes (SATA/ATA). NVMe drives expose limited
/// SMART here, so their temperature/health is filled from LibreHardwareMonitor.
/// </summary>
internal static class StorageProvider
{
    public static List<DiskInfo> Build(SensorProvider sensors)
    {
        var disks = new List<DiskInfo>();
        var temps = sensors.StorageTemperatures();

        var predict = LoadByIndex("MSStorageDriver_FailurePredictStatus");
        var smartData = LoadByIndex("MSStorageDriver_FailurePredictData");
        var thresholds = LoadByIndex("MSStorageDriver_FailurePredictThresholds");

        foreach (ManagementObject mo in Wmi.Query("SELECT * FROM Win32_DiskDrive"))
        {
            int index = mo.I32("Index");
            var d = new DiskInfo
            {
                Name = mo.Str("Caption"),
                Model = mo.Str("Model"),
                Serial = mo.Str("SerialNumber"),
                Firmware = mo.Str("FirmwareRevision"),
                BusType = mo.Str("InterfaceType"),
                MediaType = mo.Str("MediaType"),
                Size = Format.Bytes(mo.U64("Size")),
            };
            d.Extra.Add(new InfoItem("Partitions", mo.I32("Partitions").ToString()));
            d.Extra.Add(new InfoItem("Status", mo.Str("Status")));

            string media = d.MediaType, bus = d.BusType, pnp = mo.Str("PNPDeviceID");
            bool removable =
                media.Contains("Removable", StringComparison.OrdinalIgnoreCase) ||
                media.Contains("External", StringComparison.OrdinalIgnoreCase) ||
                bus.Equals("USB", StringComparison.OrdinalIgnoreCase) ||
                pnp.StartsWith("USBSTOR", StringComparison.OrdinalIgnoreCase);
            d.Extra.Add(new InfoItem("Connection",
                removable ? "Removable / external" : "Onboard (fixed)"));
            d.Extra.Add(new InfoItem("Removable", removable ? "Yes" : "No"));
            d.Extra.Add(new InfoItem("PNP device ID", pnp));

            // SMART/health is best-effort and per-disk: a failure here must not
            // drop the drive or blank the tab — just note it on the drive.
            try
            {
                if (predict.TryGetValue(index, out var ps))
                {
                    bool fail = false;
                    try { fail = (bool)ps["PredictFailure"]; } catch { }
                    d.Health = fail ? "⚠ FAILURE PREDICTED" : "Good";
                }

                // Route per drive. NVMe and SATA need different DeviceIoControl
                // commands; WMI MSStorageDriver is a fallback when present.
                if (NvmeProvider.TryRead(index, d))
                {
                    d.Extra.Add(new InfoItem("SMART source", "NVMe Health Log (IOCTL)"));
                }
                else if (AtaProvider.TryRead(index, d))
                {
                    d.Extra.Add(new InfoItem("SMART source", "ATA pass-through (IOCTL)"));
                }
                else if (smartData.TryGetValue(index, out var sd))
                {
                    var raw = GetBytes(sd, "VendorSpecific");
                    byte[]? thr = thresholds.TryGetValue(index, out var t)
                        ? GetBytes(t, "VendorSpecific") : null;
                    ParseSmart(raw, thr, d);
                    if (d.Health == "Unknown" && d.Smart.Count > 0) d.Health = "Good";
                    if (d.Smart.Count > 0) d.Extra.Add(new InfoItem("SMART source", "WMI MSStorageDriver"));
                }

                if (d.Health == "Unknown" && d.Smart.Count == 0)
                {
                    d.Health = "SMART unavailable (unsupported controller / not elevated)";
                    if (NvmeProvider.Diagnostic.Length > 0)
                        d.Extra.Add(new InfoItem("NVMe probe", NvmeProvider.Diagnostic));
                    if (AtaProvider.Diagnostic.Length > 0)
                        d.Extra.Add(new InfoItem("ATA probe", AtaProvider.Diagnostic));
                }

                var tempAttr = d.Smart.FirstOrDefault(a => a.Id is "194" or "190");
                if (tempAttr is not null && long.TryParse(OnlyDigits(tempAttr.RawValue), out var tc) && tc is > 0 and < 150)
                    d.Temperature = $"{tc} °C";
                else if (d.Temperature == "—") // not already set by NVMe log: fall back to LHM
                {
                    var key = temps.Keys.FirstOrDefault(k =>
                        d.Model.Length > 0 && k.Contains(d.Model, StringComparison.OrdinalIgnoreCase))
                        ?? temps.Keys.ElementAtOrDefault(index);
                    if (key is not null) d.Temperature = temps[key];
                }
            }
            catch (Exception ex)
            {
                d.Extra.Add(new InfoItem("SMART error", ex.Message));
            }

            try { AddVolumes(mo.Str("DeviceID"), d); } catch { /* mapping is best-effort */ }

            disks.Add(d);
        }
        return disks;
    }

    private static void AddVolumes(string diskDeviceId, DiskInfo d)
    {
        if (diskDeviceId.Length == 0) return;
        string did = diskDeviceId.Replace(@"\", @"\\");

        foreach (ManagementObject part in Wmi.Query(
            $"ASSOCIATORS OF {{Win32_DiskDrive.DeviceID='{did}'}} " +
            "WHERE AssocClass=Win32_DiskDriveToDiskPartition"))
        {
            string pName = part.Str("DeviceID");           // "Disk #0, Partition #1"
            string pType = part.Str("Type");
            string pSize = Format.Bytes(part.U64("Size"));
            bool boot = false;
            try { boot = (bool)(part["BootPartition"] ?? false); } catch { }

            bool mapped = false;
            foreach (ManagementObject ld in Wmi.Query(
                $"ASSOCIATORS OF {{Win32_DiskPartition.DeviceID='{pName.Replace(@"\", @"\\")}'}} " +
                "WHERE AssocClass=Win32_LogicalDiskToPartition"))
            {
                mapped = true;
                ulong size = ld.U64("Size"), free = ld.U64("FreeSpace");
                string pct = size > 0 ? $", {100.0 * free / size:0}% free" : "";
                string label = ld.Str("VolumeName");
                d.Volumes.Add(new InfoItem(
                    $"{ld.Str("DeviceID")}  ({pName})",
                    $"{ld.Str("FileSystem")}  {(label.Length > 0 ? $"“{label}”  " : "")}" +
                    $"{Format.Bytes(size)}  •  free {Format.Bytes(free)}{pct}"));
            }
            if (!mapped)
                d.Volumes.Add(new InfoItem(pName,
                    $"{pType}  {pSize}{(boot ? "  • boot" : "")}  (no drive letter)"));
        }
    }

    private static Dictionary<int, ManagementObject> LoadByIndex(string cls)
    {
        var map = new Dictionary<int, ManagementObject>();
        foreach (ManagementObject mo in Wmi.All(cls, @"root\wmi"))
        {
            string inst = mo.Str("InstanceName");
            // InstanceName typically ends with "_<diskIndex>".
            var m = Regex.Match(inst, @"_(\d+)\s*$");
            int idx = m.Success ? int.Parse(m.Groups[1].Value) : map.Count;
            map[idx] = mo;
        }
        return map;
    }

    private static byte[] GetBytes(ManagementObject mo, string prop)
    {
        try { return (byte[])(mo[prop] ?? Array.Empty<byte>()); }
        catch { return Array.Empty<byte>(); }
    }

    internal static void ParseSmart(byte[] data, byte[]? thr, DiskInfo d)
    {
        if (data.Length < 362) return; // 2 header + 30*12
        var thrMap = new Dictionary<int, int>();
        if (thr is { Length: >= 362 })
            for (int i = 2; i + 11 < thr.Length && i < 362; i += 12)
                if (thr[i] != 0) thrMap[thr[i]] = thr[i + 1];

        for (int i = 2; i + 11 < data.Length && i < 362; i += 12)
        {
            int id = data[i];
            if (id == 0) continue;
            int current = data[i + 3];
            int worst = data[i + 4];
            long rawv = 0;
            for (int b = 0; b < 6; b++) rawv |= (long)data[i + 5 + b] << (8 * b);
            string thresh = thrMap.TryGetValue(id, out var tv) ? tv.ToString() : "—";
            string status = "OK";
            if (thrMap.TryGetValue(id, out var tt) && tt > 0 && current <= tt) status = "⚠ BELOW THRESHOLD";

            d.Smart.Add(new SmartAttribute(
                id.ToString(),
                AttrName(id),
                current.ToString(),
                worst.ToString(),
                thresh,
                $"{rawv} (0x{rawv:X})",
                status));
        }
    }

    private static string OnlyDigits(string s)
    {
        var m = Regex.Match(s, @"\d+");
        return m.Success ? m.Value : "";
    }

    private static string AttrName(int id) => id switch
    {
        1 => "Raw Read Error Rate",
        3 => "Spin-Up Time",
        4 => "Start/Stop Count",
        5 => "Reallocated Sectors Count",
        7 => "Seek Error Rate",
        9 => "Power-On Hours",
        10 => "Spin Retry Count",
        12 => "Power Cycle Count",
        171 => "Program Fail Count",
        172 => "Erase Fail Count",
        173 => "Wear Leveling Count",
        174 => "Unexpected Power Loss",
        177 => "Wear Range Delta",
        180 => "Unused Reserved Block Count",
        181 => "Program Fail Count Total",
        182 => "Erase Fail Count Total",
        183 => "SATA Downshift Error Count",
        184 => "End-to-End Error",
        187 => "Reported Uncorrectable Errors",
        188 => "Command Timeout",
        189 => "High Fly Writes",
        190 => "Airflow Temperature",
        191 => "G-Sense Error Rate",
        192 => "Power-Off Retract Count",
        193 => "Load/Unload Cycle Count",
        194 => "Temperature",
        195 => "Hardware ECC Recovered",
        196 => "Reallocation Event Count",
        197 => "Current Pending Sector Count",
        198 => "Uncorrectable Sector Count",
        199 => "UltraDMA CRC Error Count",
        200 => "Multi-Zone Error Rate",
        202 => "Percentage Lifetime Remaining",
        231 => "SSD Life Left",
        233 => "Media Wearout Indicator",
        241 => "Total LBAs Written",
        242 => "Total LBAs Read",
        _ => $"Vendor-specific (ID {id})",
    };
}
