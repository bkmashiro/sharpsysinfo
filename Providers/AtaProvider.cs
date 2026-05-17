using System.Runtime.InteropServices;
using SysInfoHelper.Models;
using SysInfoHelper.Native;

namespace SysInfoHelper.Providers;

/// <summary>
/// Reads SATA/ATA S.M.A.R.T. via IOCTL_ATA_PASS_THROUGH issuing the ATA
/// SMART READ DATA (0xB0 / feature 0xD0) and SMART READ THRESHOLDS (0xD1)
/// commands — the route CrystalDiskInfo uses, and which works when the
/// root\wmi MSStorageDriver_* classes are not exposed by the controller.
/// Requires elevation. Returns the same 512-byte attribute structure that
/// <see cref="StorageProvider.ParseSmart"/> already understands.
/// </summary>
internal static class AtaProvider
{
    // ATA_PASS_THROUGH_EX is 48 bytes on x64; the data buffer follows it.
    private const int HeaderSize = 48;
    private const int DataSize = 512;
    private const int BufSize = HeaderSize + DataSize;

    public static string Diagnostic { get; private set; } = "";

    public static bool TryRead(int physicalDriveIndex, DiskInfo d)
    {
        byte[]? data = Command(physicalDriveIndex, feature: 0xD0); // SMART READ DATA
        if (data is null || data.All(b => b == 0))
        {
            if (Diagnostic.Length == 0) Diagnostic = "ATA: SMART READ DATA returned no data";
            return false;
        }

        byte[]? thr = Command(physicalDriveIndex, feature: 0xD1);  // SMART READ THRESHOLDS

        int before = d.Smart.Count;
        StorageProvider.ParseSmart(data, thr, d);
        if (d.Smart.Count == before) return false;

        if (d.Health is "Unknown")
            d.Health = d.Smart.Any(a => a.Status.Contains("BELOW")) ? "⚠ Caution" : "Good";
        return true;
    }

    private static byte[]? Command(int index, byte feature)
    {
        using var h = NativeMethods.CreateFileW(
            $@"\\.\PhysicalDrive{index}",
            NativeMethods.GENERIC_READ | NativeMethods.GENERIC_WRITE,
            NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE,
            IntPtr.Zero, NativeMethods.OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid)
        {
            Diagnostic = $"ATA: CreateFile(PhysicalDrive{index}) failed, Win32={Marshal.GetLastWin32Error()}";
            return null;
        }

        var buf = new byte[BufSize];
        // ---- ATA_PASS_THROUGH_EX ----
        BitConverter.GetBytes((ushort)HeaderSize).CopyTo(buf, 0);   // Length
        BitConverter.GetBytes((ushort)(NativeMethods.ATA_FLAGS_DATA_IN |
                                       NativeMethods.ATA_FLAGS_DRDY_REQUIRED)).CopyTo(buf, 2); // AtaFlags
        // PathId/TargetId/Lun/Reserved at 4..7 = 0
        BitConverter.GetBytes((uint)DataSize).CopyTo(buf, 8);       // DataTransferLength
        BitConverter.GetBytes((uint)10).CopyTo(buf, 12);            // TimeOutValue (s)
        // ReservedAsUlong at 16; padding 20..23 for 8-byte alignment
        BitConverter.GetBytes((ulong)HeaderSize).CopyTo(buf, 24);   // DataBufferOffset (ULONG_PTR)
        // PreviousTaskFile[8] at 32 = 0
        // CurrentTaskFile[8] at 40 — ATA register file:
        buf[40] = feature; // Features  (0xD0 read data / 0xD1 read thresholds)
        buf[41] = 1;       // SectorCount
        buf[42] = 1;       // LBA Low / SectorNumber (canonical SMART_RCV_DRIVE_DATA)
        buf[43] = 0x4F;    // LBA Mid   (SMART signature)
        buf[44] = 0xC2;    // LBA High  (SMART signature)
        buf[45] = 0xA0;    // Device
        buf[46] = 0xB0;    // Command   (SMART)
        buf[47] = 0;       // Reserved

        try
        {
            bool ok = NativeMethods.DeviceIoControl(
                h, NativeMethods.IOCTL_ATA_PASS_THROUGH,
                buf, BufSize, buf, BufSize, out _, IntPtr.Zero);
            if (!ok) { Diagnostic = $"ATA: IOCTL_ATA_PASS_THROUGH failed, Win32={Marshal.GetLastWin32Error()}"; return null; }
        }
        catch (Exception ex) { Diagnostic = $"ATA: IOCTL threw {ex.Message}"; return null; }

        var data = new byte[DataSize];
        Array.Copy(buf, HeaderSize, data, 0, DataSize);
        return data;
    }
}
