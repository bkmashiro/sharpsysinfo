using System.Runtime.InteropServices;
using SysInfoHelper.Models;
using SysInfoHelper.Native;

namespace SysInfoHelper.Providers;

/// <summary>
/// Reads the NVMe SMART / Health Information log page (0x02) directly via
/// DeviceIoControl(IOCTL_STORAGE_QUERY_PROPERTY) — the same mechanism
/// CrystalDiskInfo uses for NVMe drives, which the ATA MSStorageDriver_*
/// WMI classes cannot serve. Requires the process to be elevated.
/// </summary>
internal static class NvmeProvider
{
    // STORAGE_PROPERTY_QUERY layout:
    //   [0] PropertyId (DWORD)  [4] QueryType (DWORD)
    //   [8] STORAGE_PROTOCOL_SPECIFIC_DATA (10 DWORDs = 40 bytes)
    //   [48] returned log page (512 bytes)
    private const int StorageDeviceProtocolSpecificProperty = 50;
    private const int PropertyStandardQuery = 0;
    private const int ProtocolTypeNvme = 3;
    private const int NVMeDataTypeLogPage = 2;
    private const int NvmeSmartHealthLogPage = 0x02;
    private const int SpecificDataSize = 40;
    private const int LogSize = 512;
    private const int BufferSize = 8 + SpecificDataSize + LogSize; // 560
    private const int DataOffset = 8 + SpecificDataSize;           // 48

    /// <summary>Last probe outcome for diagnostics, even on success.</summary>
    public static string Diagnostic { get; private set; } = "";

    /// <summary>Fills <paramref name="d"/> with NVMe health/SMART; returns false if unavailable.</summary>
    public static bool TryRead(int physicalDriveIndex, DiskInfo d)
    {
        byte[]? log = QueryLog(physicalDriveIndex);
        if (log is null) return false;

        // Sanity: an all-zero buffer means the controller didn't answer.
        if (log.All(b => b == 0)) { Diagnostic = "NVMe: query returned all-zero log"; return false; }

        byte criticalWarning = log[0];
        int tempK = U16(log, 1);
        int tempC = tempK > 0 ? tempK - 273 : 0;
        int availSpare = log[3];
        int availSpareThreshold = log[4];
        int percentUsed = log[5];

        if (tempC is > 0 and < 150) d.Temperature = $"{tempC} °C";

        int healthPct = Math.Clamp(100 - percentUsed, 0, 100);
        d.Health = criticalWarning == 0
            ? $"Good — {healthPct}% life remaining"
            : $"⚠ {DecodeWarning(criticalWarning)} ({healthPct}% life remaining)";

        void Row(string name, string raw, string status = "OK") =>
            d.Smart.Add(new SmartAttribute("—", name, "—", "—", "—", raw, status));

        Row("Critical Warning", $"0x{criticalWarning:X2} ({DecodeWarning(criticalWarning)})",
            criticalWarning == 0 ? "OK" : "⚠ WARNING");
        Row("Composite Temperature", tempC > 0 ? $"{tempC} °C" : "—");
        Row("Available Spare", $"{availSpare} %",
            availSpare < availSpareThreshold ? "⚠ BELOW THRESHOLD" : "OK");
        Row("Available Spare Threshold", $"{availSpareThreshold} %");
        Row("Percentage Used", $"{percentUsed} %", percentUsed >= 100 ? "⚠ WORN" : "OK");
        Row("Data Units Read", DataUnits(log, 32));
        Row("Data Units Written", DataUnits(log, 48));
        Row("Host Read Commands", U128(log, 64).ToString("N0"));
        Row("Host Write Commands", U128(log, 80).ToString("N0"));
        Row("Controller Busy Time", $"{U128(log, 96):N0} min");
        Row("Power Cycles", U128(log, 112).ToString("N0"));
        Row("Power On Hours", $"{U128(log, 128):N0} h");
        Row("Unsafe Shutdowns", U128(log, 144).ToString("N0"));
        Row("Media & Data Integrity Errors", U128(log, 160).ToString("N0"),
            U128(log, 160) > 0 ? "⚠ ERRORS" : "OK");
        Row("Error Info Log Entries", U128(log, 176).ToString("N0"));
        Row("Warning Temp Time", $"{U32(log, 192):N0} min");
        Row("Critical Temp Time", $"{U32(log, 196):N0} min");

        for (int s = 0; s < 8; s++)
        {
            int tk = U16(log, 200 + s * 2);
            if (tk > 0) Row($"Temperature Sensor {s + 1}", $"{tk - 273} °C");
        }

        try { ReadIdentify(physicalDriveIndex, d); } catch { /* identify is extra, optional */ }
        return true;
    }

    private const int NVMeDataTypeIdentify = 1;
    private const int IdentifySize = 4096;

    /// <summary>Identify Controller (CNS 1) + Identify Namespace 1 (CNS 0) extras.</summary>
    private static void ReadIdentify(int index, DiskInfo d)
    {
        byte[]? ctrl = QueryIdentify(index, cns: 1, nsid: 0);
        if (ctrl is not null && ctrl.Any(b => b != 0))
        {
            string mn = Ascii(ctrl, 24, 40);
            string fr = Ascii(ctrl, 64, 8);
            uint nn = U32(ctrl, 516);
            UInt128 tnvmcap = U128(ctrl, 280);
            int mdts = ctrl[77];

            d.Extra.Add(new InfoItem("NVMe model (Identify)", mn));
            d.Extra.Add(new InfoItem("NVMe firmware (Identify)", fr));
            d.Extra.Add(new InfoItem("Number of namespaces", nn.ToString()));
            if (tnvmcap > 0)
                d.Extra.Add(new InfoItem("Total NVM capacity", Format.Bytes((ulong)tnvmcap)));
            d.Extra.Add(new InfoItem("Max data transfer (MDTS)",
                mdts == 0 ? "unlimited" : $"2^{mdts} pages"));
        }

        byte[]? ns = QueryIdentify(index, cns: 0, nsid: 1);
        if (ns is not null && ns.Any(b => b != 0))
        {
            ulong nsze = BitConverter.ToUInt64(ns, 0);
            ulong ncap = BitConverter.ToUInt64(ns, 8);
            ulong nuse = BitConverter.ToUInt64(ns, 16);
            int flbas = ns[26] & 0x0F;
            uint lbaf = U32(ns, 128 + flbas * 4);
            int lbads = (int)((lbaf >> 16) & 0xFF);
            ulong lbaBytes = lbads is > 0 and < 32 ? 1UL << lbads : 512;

            d.Extra.Add(new InfoItem("Namespace 1 size", Format.Bytes(nsze * lbaBytes)));
            d.Extra.Add(new InfoItem("Namespace 1 capacity", Format.Bytes(ncap * lbaBytes)));
            d.Extra.Add(new InfoItem("Namespace 1 in use", Format.Bytes(nuse * lbaBytes)));
            d.Extra.Add(new InfoItem("Logical block size", $"{lbaBytes} bytes"));
        }
    }

    private static string Ascii(byte[] b, int off, int len) =>
        System.Text.Encoding.ASCII.GetString(b, off, len).Trim('\0', ' ');

    private static byte[]? QueryIdentify(int index, int cns, uint nsid)
    {
        using var h = NativeMethods.CreateFileW(
            $@"\\.\PhysicalDrive{index}",
            NativeMethods.GENERIC_READ | NativeMethods.GENERIC_WRITE,
            NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE,
            IntPtr.Zero, NativeMethods.OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid) return null;

        int bufSize = 8 + SpecificDataSize + IdentifySize;
        var inBuf = new byte[bufSize];
        var outBuf = new byte[bufSize];

        BitConverter.GetBytes(StorageDeviceProtocolSpecificProperty).CopyTo(inBuf, 0);
        BitConverter.GetBytes(PropertyStandardQuery).CopyTo(inBuf, 4);
        BitConverter.GetBytes(ProtocolTypeNvme).CopyTo(inBuf, 8);       // ProtocolType
        BitConverter.GetBytes(NVMeDataTypeIdentify).CopyTo(inBuf, 12);  // DataType
        BitConverter.GetBytes(cns).CopyTo(inBuf, 16);                   // CNS
        BitConverter.GetBytes(nsid).CopyTo(inBuf, 20);                  // NSID
        BitConverter.GetBytes(SpecificDataSize).CopyTo(inBuf, 24);      // ProtocolDataOffset
        BitConverter.GetBytes(IdentifySize).CopyTo(inBuf, 28);          // ProtocolDataLength

        try
        {
            if (!NativeMethods.DeviceIoControl(
                    h, NativeMethods.IOCTL_STORAGE_QUERY_PROPERTY,
                    inBuf, bufSize, outBuf, bufSize, out _, IntPtr.Zero))
                return null;
        }
        catch { return null; }

        var data = new byte[IdentifySize];
        Array.Copy(outBuf, 8 + SpecificDataSize, data, 0, IdentifySize);
        return data;
    }

    // Adapter-level property id, used as a fallback (some RAID/USB bridges).
    private const int StorageAdapterProtocolSpecificProperty = 49;

    private static byte[]? QueryLog(int index)
    {
        using var h = NativeMethods.CreateFileW(
            $@"\\.\PhysicalDrive{index}",
            NativeMethods.GENERIC_READ | NativeMethods.GENERIC_WRITE,
            NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE,
            IntPtr.Zero, NativeMethods.OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid)
        {
            Diagnostic = $"NVMe: CreateFile(PhysicalDrive{index}) failed, Win32={Marshal.GetLastWin32Error()}";
            return null;
        }

        // smartmontools/CrystalDiskInfo try device-level first, then adapter-level;
        // and namespace 0 then 0xFFFFFFFF (all namespaces).
        foreach (int propId in new[] { StorageDeviceProtocolSpecificProperty, StorageAdapterProtocolSpecificProperty })
        foreach (uint nsid in new uint[] { 0, 0xFFFFFFFF })
        {
            var inBuf = new byte[BufferSize];
            var outBuf = new byte[BufferSize];

            BitConverter.GetBytes(propId).CopyTo(inBuf, 0);
            BitConverter.GetBytes(PropertyStandardQuery).CopyTo(inBuf, 4);
            BitConverter.GetBytes(ProtocolTypeNvme).CopyTo(inBuf, 8);        // ProtocolType
            BitConverter.GetBytes(NVMeDataTypeLogPage).CopyTo(inBuf, 12);    // DataType
            BitConverter.GetBytes(NvmeSmartHealthLogPage).CopyTo(inBuf, 16); // ProtocolDataRequestValue
            BitConverter.GetBytes(nsid).CopyTo(inBuf, 20);                   // RequestSubValue (NSID)
            BitConverter.GetBytes(SpecificDataSize).CopyTo(inBuf, 24);       // ProtocolDataOffset
            BitConverter.GetBytes(LogSize).CopyTo(inBuf, 28);                // ProtocolDataLength

            bool ok;
            int err = 0, ret = 0;
            try
            {
                ok = NativeMethods.DeviceIoControl(
                    h, NativeMethods.IOCTL_STORAGE_QUERY_PROPERTY,
                    inBuf, BufferSize, outBuf, BufferSize, out ret, IntPtr.Zero);
                if (!ok) err = Marshal.GetLastWin32Error();
            }
            catch (Exception ex) { Diagnostic = $"NVMe: IOCTL threw {ex.Message}"; return null; }

            if (!ok)
            {
                Diagnostic = $"NVMe: IOCTL failed propId={propId} nsid=0x{nsid:X} Win32={err}";
                continue;
            }

            var log = new byte[LogSize];
            Array.Copy(outBuf, DataOffset, log, 0, LogSize);
            if (log.Any(b => b != 0))
            {
                Diagnostic = $"NVMe: OK via propId={propId} nsid=0x{nsid:X} ({ret} bytes)";
                return log;
            }
        }
        if (Diagnostic.Length == 0) Diagnostic = "NVMe: all property/namespace combinations returned empty";
        return null;
    }

    private static int U16(byte[] b, int o) => b[o] | (b[o + 1] << 8);
    private static uint U32(byte[] b, int o) => BitConverter.ToUInt32(b, o);

    private static UInt128 U128(byte[] b, int o)
    {
        ulong lo = BitConverter.ToUInt64(b, o);
        ulong hi = BitConverter.ToUInt64(b, o + 8);
        return new UInt128(hi, lo);
    }

    // Data Units are in 1000 * 512-byte units per the NVMe spec.
    private static string DataUnits(byte[] b, int o)
    {
        UInt128 units = U128(b, o);
        double tb = (double)units * 1000 * 512 / 1_000_000_000_000d;
        return $"{tb:0.##} TB ({units:N0} units)";
    }

    private static string DecodeWarning(byte w)
    {
        if (w == 0) return "none";
        var f = new List<string>();
        if ((w & 0x01) != 0) f.Add("spare below threshold");
        if ((w & 0x02) != 0) f.Add("temperature out of range");
        if ((w & 0x04) != 0) f.Add("NVM reliability degraded");
        if ((w & 0x08) != 0) f.Add("media read-only");
        if ((w & 0x10) != 0) f.Add("volatile backup failed");
        if ((w & 0x20) != 0) f.Add("persistent memory read-only");
        return string.Join("; ", f);
    }
}
