using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Winch.Features.Performance;

public sealed record TopAppInfo(string Name, double MemoryMb, double UsagePercent, ImageSource? Icon);

public sealed record PerformanceSnapshot(
    double CpuPercent,
    double RamPercent,
    double RamUsedGb,
    double RamTotalGb,
    double DiskPercent,
    double DiskUsedGb,
    double DiskTotalGb,
    double DownloadBytesPerSec,
    double UploadBytesPerSec,
    long? PingMs,
    string ActiveInterface,
    IReadOnlyList<TopAppInfo> TopApps);

/// <summary>
/// Zero-dependency Windows hardware & network telemetry collector (GetSystemTimes, GlobalMemoryStatusEx, NIC delta, ICMP Ping).
/// </summary>
public sealed class PerformanceMonitorService
{
    private ulong _prevIdle, _prevKernel, _prevUser;
    private long _prevRx, _prevTx;
    private long _prevNetTick;
    private long? _lastPingMs;
    private bool _pingInFlight;

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out ulong idleTime, out ulong kernelTime, out ulong userTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string lpszFile, int nIconIndex, IntPtr[]? phiconLarge, IntPtr[]? phiconSmall, uint nIcons);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private static readonly Dictionary<string, ImageSource?> IconCache = new(StringComparer.OrdinalIgnoreCase);

    public PerformanceMonitorService()
    {
        GetSystemTimes(out _prevIdle, out _prevKernel, out _prevUser);
        (_prevRx, _prevTx, _) = ReadNetworkBytes();
        _prevNetTick = Environment.TickCount64;
    }

    public PerformanceSnapshot Sample(bool includePing, string pingHost, bool includeTopApps)
    {
        double cpu = ReadCpuPercent();
        (double ramPct, double ramUsed, double ramTotal) = ReadMemory();
        (double diskPct, double diskUsed, double diskTotal) = ReadPrimaryDisk();

        long now = Environment.TickCount64;
        (long rx, long tx, string nicName) = ReadNetworkBytes();
        double dtSec = Math.Max(0.2, (now - _prevNetTick) / 1000.0);
        double downBps = Math.Max(0, (rx - _prevRx) / dtSec);
        double upBps = Math.Max(0, (tx - _prevTx) / dtSec);
        _prevRx = rx;
        _prevTx = tx;
        _prevNetTick = now;

        if (includePing && !_pingInFlight)
        {
            _ = RefreshPingAsync(string.IsNullOrWhiteSpace(pingHost) ? "1.1.1.1" : pingHost);
        }

        IReadOnlyList<TopAppInfo> topApps = includeTopApps ? ReadTopApps(ramTotal * 1024.0 * 1024.0 * 1024.0) : [];

        return new PerformanceSnapshot(
            cpu, ramPct, ramUsed, ramTotal,
            diskPct, diskUsed, diskTotal,
            downBps, upBps, _lastPingMs, nicName, topApps);
    }

    public static string FormatSpeed(double bytesPerSec, string unit)
    {
        if (string.Equals(unit, "MBps", StringComparison.Ordinal) || string.Equals(unit, "MB/s", StringComparison.Ordinal))
        {
            double mb = bytesPerSec / (1024.0 * 1024.0);
            if (mb >= 1.0) return $"{mb:0.0} MBps";
            return $"{bytesPerSec / 1024.0:0} KBps";
        }

        double mbps = (bytesPerSec * 8.0) / 1_000_000.0;
        if (mbps >= 1.0) return $"{mbps:0.0} Mbps";
        return $"{(bytesPerSec * 8.0) / 1_000.0:0} Kbps";
    }

    private double ReadCpuPercent()
    {
        if (!GetSystemTimes(out ulong idle, out ulong kernel, out ulong user)) return 0;

        ulong dIdle = idle - _prevIdle;
        ulong dKernel = kernel - _prevKernel;
        ulong dUser = user - _prevUser;
        _prevIdle = idle;
        _prevKernel = kernel;
        _prevUser = user;

        ulong total = dKernel + dUser;
        if (total == 0) return 0;
        return Math.Clamp((1.0 - (double)dIdle / total) * 100.0, 0, 100);
    }

    private static (double Pct, double UsedGb, double TotalGb) ReadMemory()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref mem) || mem.ullTotalPhys == 0) return (0, 0, 0);

        double totalGb = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
        double usedGb = (mem.ullTotalPhys - mem.ullAvailPhys) / (1024.0 * 1024.0 * 1024.0);
        double pct = Math.Clamp((usedGb / totalGb) * 100.0, 0.0, 100.0);
        return (pct, usedGb, totalGb);
    }

    private static (double Pct, double UsedGb, double TotalGb) ReadPrimaryDisk()
    {
        try
        {
            var sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
            var drive = new DriveInfo(sysRoot);
            if (!drive.IsReady || drive.TotalSize == 0) return (0, 0, 0);
            double totalGb = drive.TotalSize / (1024.0 * 1024.0 * 1024.0);
            double usedGb = (drive.TotalSize - drive.AvailableFreeSpace) / (1024.0 * 1024.0 * 1024.0);
            return (usedGb / totalGb * 100.0, usedGb, totalGb);
        }
        catch
        {
            return (0, 0, 0);
        }
    }

    private static (long Rx, long Tx, string Name) ReadNetworkBytes()
    {
        long rx = 0, tx = 0;
        string activeName = "Offline";
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var stats = nic.GetIPStatistics();
                rx += stats.BytesReceived;
                tx += stats.BytesSent;
                if (activeName == "Offline") activeName = nic.Name;
            }
        }
        catch { }
        return (rx, tx, activeName);
    }

    private async Task RefreshPingAsync(string host)
    {
        _pingInFlight = true;
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(host, 1500);
            _lastPingMs = reply.Status == IPStatus.Success ? reply.RoundtripTime : null;
        }
        catch
        {
            _lastPingMs = null;
        }
        finally
        {
            _pingInFlight = false;
        }
    }

    private static IReadOnlyList<TopAppInfo> ReadTopApps(double totalRamBytes)
    {
        var memMap = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var pathMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id <= 4) continue;
                long ws = p.WorkingSet64;
                if (ws <= 0) continue;
                string name = p.ProcessName;
                memMap[name] = memMap.TryGetValue(name, out long cur) ? cur + ws : ws;
                if (!pathMap.ContainsKey(name) && !IconCache.ContainsKey(name))
                {
                    try
                    {
                        string? exe = p.MainModule?.FileName;
                        if (!string.IsNullOrWhiteSpace(exe)) pathMap[name] = exe;
                    }
                    catch { }
                }
            }
            catch { }
            finally { p.Dispose(); }
        }

        double denom = Math.Max(1.0, totalRamBytes);
        return memMap
            .OrderByDescending(kv => kv.Value)
            .Take(5)
            .Select(kv =>
            {
                string name = kv.Key;
                ImageSource? icon = GetCachedAppIcon(name, pathMap.GetValueOrDefault(name));
                double pct = Math.Clamp((kv.Value / denom) * 100.0, 0.1, 99.9);
                return new TopAppInfo(name, kv.Value / (1024.0 * 1024.0), pct, icon);
            })
            .ToList();
    }

    private static ImageSource? GetCachedAppIcon(string processName, string? exePath)
    {
        if (IconCache.TryGetValue(processName, out var cached)) return cached;
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            IconCache[processName] = null;
            return null;
        }

        ImageSource? result = null;
        try
        {
            var small = new IntPtr[1];
            uint count = ExtractIconEx(exePath, 0, null, small, 1);
            if (count > 0 && small[0] != IntPtr.Zero)
            {
                try
                {
                    var src = Imaging.CreateBitmapSourceFromHIcon(
                        small[0], Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(20, 20));
                    src.Freeze();
                    result = src;
                }
                finally
                {
                    DestroyIcon(small[0]);
                }
            }
        }
        catch { }

        IconCache[processName] = result;
        return result;
    }
}
