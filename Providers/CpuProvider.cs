using System.Management;
using System.Runtime.Intrinsics.X86;
using System.Text;
using SysInfoHelper.Models;
using SysInfoHelper.Native;

namespace SysInfoHelper.Providers;

/// <summary>CPU identity and feature flags from the CPUID instruction, enriched with WMI.</summary>
internal static class CpuProvider
{
    public static InfoSection Build()
    {
        var s = new InfoSection { Name = "CPU" };

        // ---- CPUID (P/Invoke-free hardware intrinsic) ----
        if (X86Base.IsSupported)
        {
            var (vendor, brand, maxLeaf, maxExt) = Identify();
            s.Add("Vendor", vendor);
            s.Add("Brand string", brand);

            var (eax, _, ecx, edx) = X86Base.CpuId(1, 0);
            int stepping = eax & 0xF;
            int model = (eax >> 4) & 0xF;
            int family = (eax >> 8) & 0xF;
            int extModel = (eax >> 16) & 0xF;
            int extFamily = (eax >> 20) & 0xFF;
            int dispFamily = family == 0xF ? family + extFamily : family;
            int dispModel = (family is 0x6 or 0xF) ? (extModel << 4) | model : model;

            s.Add("Family", $"{dispFamily} (0x{dispFamily:X})");
            s.Add("Model", $"{dispModel} (0x{dispModel:X})");
            s.Add("Stepping", stepping);
            s.Add("CPUID signature", $"0x{eax:X8}");

            var flags = DecodeFeatures(edx, ecx, maxLeaf, maxExt);
            s.Add("Instruction sets", flags.Count == 0 ? "—" : string.Join(", ", flags));
        }
        else
        {
            s.Add("CPUID", "Not available on this architecture");
        }

        // ---- WMI Win32_Processor (per socket) ----
        int sockets = 0;
        foreach (ManagementObject mo in Wmi.All("Win32_Processor"))
        {
            sockets++;
            var g = s.Group($"Socket {sockets}: {mo.Str("Name")}");
            g.Add("Description", mo.Str("Description"));
            g.Add("Socket", mo.Str("SocketDesignation"));
            g.Add("Cores", mo.I32("NumberOfCores"));
            g.Add("Logical processors", mo.I32("NumberOfLogicalProcessors"));
            g.Add("Max clock", Format.Mhz(mo.I32("MaxClockSpeed")));
            g.Add("Current clock", Format.Mhz(mo.I32("CurrentClockSpeed")));
            g.Add("Bus/ext clock", Format.Mhz(mo.I32("ExtClock")));
            g.Add("L2 cache", $"{mo.I32("L2CacheSize")} KB");
            g.Add("L3 cache", $"{mo.I32("L3CacheSize")} KB");
            g.Add("Address width", $"{mo.I32("AddressWidth")}-bit");
            g.Add("Virtualization firmware enabled", mo.Str("VirtualizationFirmwareEnabled"));
            g.Add("Voltage (caps)", mo.Str("CurrentVoltage"));
            g.Add("Processor ID", mo.Str("ProcessorId"));
            g.Add("Revision", mo.Str("Revision"));
        }
        s.Add("Physical sockets", sockets);
        s.Add("Logical processors (OS)", Environment.ProcessorCount);

        AddTopology(s);
        return s;
    }

    private static void AddTopology(InfoSection s)
    {
        uint len = 0;
        NativeMethods.GetLogicalProcessorInformationEx(NativeMethods.RelationAll, IntPtr.Zero, ref len);
        if (len == 0) return;

        IntPtr buf = System.Runtime.InteropServices.Marshal.AllocHGlobal((int)len);
        try
        {
            if (!NativeMethods.GetLogicalProcessorInformationEx(NativeMethods.RelationAll, buf, ref len))
                return;

            int cores = 0, logical = 0, packages = 0, numa = 0;
            bool smt = false;
            // (level,type,size) -> instance count
            var caches = new Dictionary<(int lvl, int type, uint size, int line, int assoc), int>();

            int off = 0;
            while (off + 8 <= len)
            {
                int rel = System.Runtime.InteropServices.Marshal.ReadInt32(buf, off);
                int size = System.Runtime.InteropServices.Marshal.ReadInt32(buf, off + 4);
                if (size <= 0) break;

                switch (rel)
                {
                    case NativeMethods.RelationProcessorCore:
                        cores++;
                        byte flags = System.Runtime.InteropServices.Marshal.ReadByte(buf, off + 8);
                        if ((flags & 1) != 0) smt = true;
                        ushort groups = (ushort)System.Runtime.InteropServices.Marshal.ReadInt16(buf, off + 30);
                        for (int g = 0; g < groups; g++)
                        {
                            long mask = System.Runtime.InteropServices.Marshal.ReadInt64(buf, off + 32 + g * 16);
                            logical += System.Numerics.BitOperations.PopCount((ulong)mask);
                        }
                        break;
                    case NativeMethods.RelationProcessorPackage: packages++; break;
                    case NativeMethods.RelationNumaNode: numa++; break;
                    case NativeMethods.RelationCache:
                        int lvl = System.Runtime.InteropServices.Marshal.ReadByte(buf, off + 8);
                        int assoc = System.Runtime.InteropServices.Marshal.ReadByte(buf, off + 9);
                        int line = (ushort)System.Runtime.InteropServices.Marshal.ReadInt16(buf, off + 10);
                        uint csize = (uint)System.Runtime.InteropServices.Marshal.ReadInt32(buf, off + 12);
                        int ctype = System.Runtime.InteropServices.Marshal.ReadInt32(buf, off + 16);
                        var key = (lvl, ctype, csize, line, assoc);
                        caches[key] = caches.GetValueOrDefault(key) + 1;
                        break;
                }
                off += size;
            }

            var g2 = s.Group("Topology & Cache");
            g2.Add("Physical cores", cores);
            g2.Add("Logical processors", logical);
            g2.Add("Hyper-Threading / SMT", smt ? "Enabled" : "Not present");
            g2.Add("Threads per core", cores > 0 ? $"{(double)logical / cores:0.#}" : "—");
            g2.Add("Processor packages", packages);
            g2.Add("NUMA nodes", numa);

            foreach (var c in caches.OrderBy(c => c.Key.lvl).ThenBy(c => c.Key.type))
            {
                string tname = c.Key.type switch
                {
                    0 => "Unified", 1 => "Instruction", 2 => "Data", 3 => "Trace", _ => "?"
                };
                uint kb = c.Key.size / 1024;
                uint totalKb = kb * (uint)c.Value;
                string totalTxt = totalKb >= 1024 ? $"{totalKb / 1024.0:0.##} MB" : $"{totalKb} KB";
                string assocTxt = c.Key.assoc == 0xFF ? "fully assoc." : $"{c.Key.assoc}-way";
                g2.Add($"L{c.Key.lvl} {tname}",
                    $"{c.Value} × {kb} KB = {totalTxt}  ({assocTxt}, {c.Key.line} B line)");
            }
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FreeHGlobal(buf);
        }
    }

    private static (string vendor, string brand, int maxLeaf, int maxExt) Identify()
    {
        var (eax0, ebx0, ecx0, edx0) = X86Base.CpuId(0, 0);
        string vendor = FromRegs(ebx0, edx0, ecx0);

        int maxExt = unchecked((int)0x80000000);
        var (eaxE, _, _, _) = X86Base.CpuId(maxExt, 0);
        var sb = new StringBuilder();
        if ((uint)eaxE >= 0x80000004)
        {
            foreach (int leaf in new[] { unchecked((int)0x80000002), unchecked((int)0x80000003), unchecked((int)0x80000004) })
            {
                var (a, b, c, d) = X86Base.CpuId(leaf, 0);
                sb.Append(FromRegs(a, b, c, d));
            }
        }
        string brand = sb.ToString().Trim('\0', ' ');
        return (vendor, string.IsNullOrEmpty(brand) ? "—" : brand, eax0, eaxE);
    }

    private static string FromRegs(params int[] regs)
    {
        var bytes = new byte[regs.Length * 4];
        for (int i = 0; i < regs.Length; i++)
            BitConverter.GetBytes(regs[i]).CopyTo(bytes, i * 4);
        return Encoding.ASCII.GetString(bytes).TrimEnd('\0');
    }

    private static List<string> DecodeFeatures(int edx1, int ecx1, int maxLeaf, int maxExt)
    {
        var f = new List<string>();
        void Bit(bool cond, string name) { if (cond) f.Add(name); }

        Bit((edx1 & (1 << 23)) != 0, "MMX");
        Bit((edx1 & (1 << 25)) != 0, "SSE");
        Bit((edx1 & (1 << 26)) != 0, "SSE2");
        Bit((ecx1 & (1 << 0)) != 0, "SSE3");
        Bit((ecx1 & (1 << 9)) != 0, "SSSE3");
        Bit((ecx1 & (1 << 19)) != 0, "SSE4.1");
        Bit((ecx1 & (1 << 20)) != 0, "SSE4.2");
        Bit((ecx1 & (1 << 28)) != 0, "AVX");
        Bit((ecx1 & (1 << 12)) != 0, "FMA3");
        Bit((ecx1 & (1 << 25)) != 0, "AES");
        Bit((ecx1 & (1 << 30)) != 0, "RDRAND");
        Bit((ecx1 & (1 << 31)) != 0, "Hypervisor");

        if ((uint)maxLeaf >= 7)
        {
            var (_, ebx7, ecx7, _) = X86Base.CpuId(7, 0);
            Bit((ebx7 & (1 << 5)) != 0, "AVX2");
            Bit((ebx7 & (1 << 3)) != 0, "BMI1");
            Bit((ebx7 & (1 << 8)) != 0, "BMI2");
            Bit((ebx7 & (1 << 16)) != 0, "AVX-512F");
            Bit((ebx7 & (1 << 29)) != 0, "SHA");
            Bit((ecx7 & (1 << 8)) != 0, "GFNI");
        }

        if ((uint)maxExt >= 0x80000001)
        {
            var (_, _, ecxE, edxE) = X86Base.CpuId(unchecked((int)0x80000001), 0);
            Bit((edxE & (1 << 29)) != 0, "x86-64 (LM)");
            Bit((edxE & (1 << 20)) != 0, "NX");
            Bit((ecxE & (1 << 5)) != 0, "LZCNT/ABM");
        }
        return f;
    }
}
