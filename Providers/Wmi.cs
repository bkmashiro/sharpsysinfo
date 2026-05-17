using System.Management;

namespace SysInfoHelper.Providers;

/// <summary>Convenience wrapper over System.Management WMI queries.</summary>
internal static class Wmi
{
    public static IEnumerable<ManagementObject> Query(string wql, string scope = @"root\cimv2")
    {
        ManagementObjectSearcher? searcher = null;
        ManagementObjectCollection.ManagementObjectEnumerator? en = null;
        try
        {
            searcher = new ManagementObjectSearcher(scope, wql);
            en = searcher.Get().GetEnumerator();
        }
        catch
        {
            searcher?.Dispose();
            yield break; // WMI class missing / access denied — degrade quietly.
        }

        // WMI defers most failures to enumeration time (MoveNext), not Get().
        // A class like MSStorageDriver_* that is "not supported" on this hardware
        // throws here, so the whole loop must tolerate it.
        while (true)
        {
            ManagementObject? mo = null;
            try
            {
                if (!en.MoveNext()) break;
                mo = (ManagementObject)en.Current;
            }
            catch
            {
                break; // stop enumerating this class, keep whatever we already yielded
            }
            if (mo is not null) yield return mo;
        }
        searcher.Dispose();
    }

    public static IEnumerable<ManagementObject> All(string className, string scope = @"root\cimv2")
        => Query($"SELECT * FROM {className}", scope);

    public static string Str(this ManagementObject mo, string prop)
    {
        try { return mo[prop]?.ToString()?.Trim() ?? ""; }
        catch { return ""; }
    }

    public static ulong U64(this ManagementObject mo, string prop)
    {
        try { return mo[prop] is null ? 0 : Convert.ToUInt64(mo[prop]); }
        catch { return 0; }
    }

    public static long I64(this ManagementObject mo, string prop)
    {
        try { return mo[prop] is null ? 0 : Convert.ToInt64(mo[prop]); }
        catch { return 0; }
    }

    public static int I32(this ManagementObject mo, string prop)
    {
        try { return mo[prop] is null ? 0 : Convert.ToInt32(mo[prop]); }
        catch { return 0; }
    }
}
