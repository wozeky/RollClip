using System.Globalization;
using System.Runtime.InteropServices;

namespace RollClip.Core;

public readonly record struct SystemMemorySnapshot(long TotalPhysicalBytes, long AvailablePhysicalBytes)
{
    public bool IsValid => TotalPhysicalBytes > 0 && AvailablePhysicalBytes >= 0 && AvailablePhysicalBytes <= TotalPhysicalBytes;
}

public static class SystemMemory
{
    public static SystemMemorySnapshot? Query()
    {
        if (OperatingSystem.IsWindows())
            return QueryWindows();
        if (OperatingSystem.IsLinux())
            return QueryLinux();
        return QueryManagedFallback();
    }

    private static SystemMemorySnapshot? QueryWindows()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status) || status.TotalPhys == 0)
            return QueryManagedFallback();
        var total = (long)Math.Min(status.TotalPhys, (ulong)long.MaxValue);
        var avail = (long)Math.Min(status.AvailPhys, (ulong)total);
        return new SystemMemorySnapshot(total, avail);
    }

    private static SystemMemorySnapshot? QueryLinux()
    {
        try
        {
            if (!File.Exists("/proc/meminfo"))
                return QueryManagedFallback();
            long totalKiB = -1;
            long availKiB = -1;
            long freeKiB = -1;
            foreach (var line in File.ReadLines("/proc/meminfo"))
            {
                if (totalKiB < 0 && TryParseMemInfoKiB(line, "MemTotal:", out var t))
                    totalKiB = t;
                else if (availKiB < 0 && TryParseMemInfoKiB(line, "MemAvailable:", out var a))
                    availKiB = a;
                else if (freeKiB < 0 && TryParseMemInfoKiB(line, "MemFree:", out var f))
                    freeKiB = f;
                if (totalKiB >= 0 && availKiB >= 0)
                    break;
            }
            if (totalKiB > 0)
            {
                var total = totalKiB * 1024L;
                var avail = Math.Clamp((availKiB >= 0 ? availKiB : Math.Max(0, freeKiB)) * 1024L, 0, total);
                return new SystemMemorySnapshot(total, avail);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return QueryManagedFallback();
    }

    internal static bool TryParseMemInfoKiB(string line, string prefix, out long kib)
    {
        kib = 0;
        if (!line.StartsWith(prefix, StringComparison.Ordinal))
            return false;
        var span = line.AsSpan(prefix.Length).Trim();
        var space = span.IndexOf(' ');
        if (space > 0)
            span = span[..space];
        return long.TryParse(span, NumberStyles.None, CultureInfo.InvariantCulture, out kib) && kib >= 0;
    }

    private static SystemMemorySnapshot? QueryManagedFallback()
    {
        var info = GC.GetGCMemoryInfo();
        if (info.TotalAvailableMemoryBytes <= 0)
            return null;
        var total = info.TotalAvailableMemoryBytes;
        var used = Math.Clamp(info.MemoryLoadBytes, 0, total);
        return new SystemMemorySnapshot(total, Math.Max(0, total - used));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
}
