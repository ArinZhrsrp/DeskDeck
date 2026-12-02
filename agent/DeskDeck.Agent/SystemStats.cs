using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace DeskDeck.Agent;

/// <summary>The PC page's numbers. Percentages are 0-100; null where this computer cannot tell.</summary>
public sealed record PcStats(string Cpu, double? CpuPercent, double? GpuPercent, string? Gpu, long MemUsed, long MemTotal,
    long NetDownPerSec, long NetUpPerSec, long At);

/// <summary>
/// Samples CPU, GPU, memory and network once a second in the background, so a phone asking (every second, or through
/// the event stream) gets the last reading at once. macOS: Mach CPU ticks, vm_stat, ioreg for the GPU. Windows:
/// GetSystemTimes, GlobalMemoryStatusEx (the GPU is not read yet). Network on both: the interfaces' byte counters.
/// </summary>
public sealed partial class SystemStats : BackgroundService
{
    private volatile PcStats _last = new("CPU", null, null, null, 0, 0, 0, 0, 0);
    private readonly string _cpuName = CpuName();
    private readonly string? _gpuName = OperatingSystem.IsMacOS() ? "GPU" : null;

    public PcStats Current => _last;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var (idle0, total0) = CpuTimes();
        var (rx0, tx0) = NetBytes();
        var t0 = Stopwatch.GetTimestamp();
        long tick = 0;
        double? gpu = null;
        (long Used, long Total) mem = (0, 0);
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(1000, ct); } catch (OperationCanceledException) { break; }
            try
            {
                var (idle, total) = CpuTimes();
                double? cpu = total > total0 ? Math.Round(100.0 * (1 - (double)(idle - idle0) / (total - total0)), 1) : null;
                (idle0, total0) = (idle, total);
                var (rx, tx) = NetBytes();
                var t = Stopwatch.GetTimestamp();
                var seconds = Math.Max(0.001, (t - t0) / (double)Stopwatch.Frequency);
                var down = rx >= rx0 ? (long)((rx - rx0) / seconds) : 0;
                var up = tx >= tx0 ? (long)((tx - tx0) / seconds) : 0;
                (rx0, tx0, t0) = (rx, tx, t);
                // the slower readings start a helper (vm_stat, ioreg): every few seconds is enough
                if (tick % 5 == 0) mem = Memory();
                if (tick % 2 == 0) gpu = GpuPercent();
                tick++;
                _last = new(_cpuName, cpu is { } c ? Math.Clamp(c, 0, 100) : null, gpu, _gpuName, mem.Used, mem.Total, down, up,
                    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            }
            catch { /* one bad reading is skipped */ }
        }
    }

    // ---------------------------------------------------------------- CPU

    /// <summary>Cumulative CPU ticks (idle, total); the load is the change in busy ticks over the change in all ticks.</summary>
    internal static (long Idle, long Total) CpuTimes()
    {
        if (OperatingSystem.IsMacOS())
        {
            var ticks = new int[4]; // user, system, idle, nice
            var count = 4;
            if (host_statistics(mach_host_self(), 3 /* HOST_CPU_LOAD_INFO */, ticks, ref count) != 0) return (0, 0);
            return ((uint)ticks[2], (long)(uint)ticks[0] + (uint)ticks[1] + (uint)ticks[2] + (uint)ticks[3]);
        }
        if (OperatingSystem.IsWindows() && GetSystemTimes(out var idle, out var kernel, out var user))
            return (idle, kernel + user); // kernel time includes idle time
        return (0, 0);
    }

    private static string CpuName()
    {
        if (OperatingSystem.IsMacOS()) return Sh.Run("sysctl", "-n", "machdep.cpu.brand_string")?.Trim() is { Length: > 0 } n ? n : "CPU";
        return Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") is { Length: > 0 } w ? w : "CPU";
    }

    // ---------------------------------------------------------------- memory

    internal static (long Used, long Total) Memory()
    {
        if (OperatingSystem.IsMacOS())
        {
            var total = long.TryParse(Sh.Run("sysctl", "-n", "hw.memsize")?.Trim(), out var t) ? t : 0;
            var vm = Sh.Run("vm_stat") ?? "";
            return (MacUsedMemory(vm), total);
        }
        if (OperatingSystem.IsWindows())
        {
            var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (GlobalMemoryStatusEx(ref status)) return ((long)(status.TotalPhys - status.AvailPhys), (long)status.TotalPhys);
        }
        return (0, 0);
    }

    /// <summary>Memory in use as Activity Monitor counts it: app memory (anonymous less purgeable), wired and compressed.</summary>
    internal static long MacUsedMemory(string vmStat)
    {
        var page = PageSizeRe().Match(vmStat) is { Success: true } ps ? long.Parse(ps.Groups[1].Value, CultureInfo.InvariantCulture) : 4096;
        long Pages(string name) => Regex.Match(vmStat, $@"{Regex.Escape(name)}:\s+(\d+)") is { Success: true } m ? long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        var anon = Pages("Anonymous pages");
        var app = anon > 0 ? Math.Max(0, anon - Pages("Pages purgeable")) : Pages("Pages active");
        return (app + Pages("Pages wired down") + Pages("Pages occupied by compressor")) * page;
    }

    // ---------------------------------------------------------------- GPU

    private static double? GpuPercent()
    {
        if (!OperatingSystem.IsMacOS()) return null;
        return ParseGpu(Sh.Run("ioreg", "-r", "-d", "1", "-c", "IOAccelerator"));
    }

    /// <summary>The busiest GPU's "Device Utilization %" from ioreg (Apple silicon and most Intel/AMD Macs report it).</summary>
    internal static double? ParseGpu(string? ioreg)
    {
        if (string.IsNullOrEmpty(ioreg)) return null;
        var values = GpuRe().Matches(ioreg).Select(m => double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToList();
        return values.Count > 0 ? Math.Clamp(values.Max(), 0, 100) : null;
    }

    // ---------------------------------------------------------------- network

    private static (long Rx, long Tx) NetBytes()
    {
        long rx = 0, tx = 0;
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            try { var s = ni.GetIPStatistics(); rx += s.BytesReceived; tx += s.BytesSent; } catch { /* some virtual interfaces refuse */ }
        }
        return (rx, tx);
    }

    // ---------------------------------------------------------------- native

    [DllImport("/usr/lib/libSystem.dylib")] private static extern uint mach_host_self();
    [DllImport("/usr/lib/libSystem.dylib")] private static extern int host_statistics(uint host, int flavor, [In, Out] int[] info, ref int count);
    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);

    [GeneratedRegex(@"page size of (\d+) bytes")] private static partial Regex PageSizeRe();
    [GeneratedRegex(@"""Device Utilization %""\s*=\s*(\d+)")] private static partial Regex GpuRe();
}
