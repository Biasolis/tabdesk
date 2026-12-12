using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using TabDeck.Models;

namespace TabDeck.Services;

/// <summary>
/// Collects lightweight Windows CPU, memory, disk, active window, and LAN address telemetry.
/// </summary>
public sealed class SystemTelemetryService
{
    private readonly WindowsAudioService _audioService;
    private readonly int _port;
    private readonly object _cpuLock = new();

    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private bool _hasPrevCpuSample;

    public SystemTelemetryService(WindowsAudioService audioService, IConfiguration configuration)
    {
        _audioService = audioService;
        _port = configuration.GetValue("Server:Port", 5077);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTimeStruct
    {
        public uint LowDateTime;
        public uint HighDateTime;

        public ulong ToUInt64() => ((ulong)HighDateTime << 32) | LowDateTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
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
    private static extern bool GetSystemTimes(out FileTimeStruct idleTime, out FileTimeStruct kernelTime, out FileTimeStruct userTime);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);

    public SystemTelemetry Capture()
    {
        var cpu = SampleCpuPercent();
        var (memUsedGb, memTotalGb, memPct) = SampleMemory();
        var (diskUsedGb, diskTotalGb, diskPct) = SampleSystemDisk();
        var uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);

        return new SystemTelemetry
        {
            CpuPercent = Math.Round(cpu, 1),
            MemoryUsedGb = Math.Round(memUsedGb, 2),
            MemoryTotalGb = Math.Round(memTotalGb, 2),
            MemoryPercent = Math.Round(memPct, 1),
            DiskUsedGb = Math.Round(diskUsedGb, 1),
            DiskTotalGb = Math.Round(diskTotalGb, 1),
            DiskPercent = Math.Round(diskPct, 1),
            Uptime = FormatUptime(uptime),
            ActiveWindowTitle = ReadForegroundWindowTitle(),
            Audio = _audioService.GetState(),
            LanUrls = GetLanUrls(),
            Timestamp = DateTimeOffset.UtcNow
        };
    }

    public List<string> GetLanUrls()
    {
        var urls = new List<string>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                // Skip virtual WSL/Hyper-V/Docker adapters when possible unless nothing else exists
                var desc = nic.Description.ToLowerInvariant();
                if (desc.Contains("virtual") || desc.Contains("hyper-v") || desc.Contains("wsl") || desc.Contains("vethernet"))
                {
                    continue;
                }

                foreach (var addr in nic.GetIPProperties().UnicastAddresses)
                {
                    if (addr.Address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        urls.Add($"http://{addr.Address}:{_port}");
                    }
                }
            }
        }
        catch
        {
            // Ignore network enumeration issues
        }

        if (urls.Count == 0)
        {
            urls.Add($"http://localhost:{_port}");
        }

        return urls.Distinct().ToList();
    }

    private double SampleCpuPercent()
    {
        lock (_cpuLock)
        {
            if (!GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
            {
                return 0;
            }

            var idle = idleFt.ToUInt64();
            var kernel = kernelFt.ToUInt64();
            var user = userFt.ToUInt64();

            if (!_hasPrevCpuSample)
            {
                _prevIdle = idle;
                _prevKernel = kernel;
                _prevUser = user;
                _hasPrevCpuSample = true;
                return 0;
            }

            var idleDiff = idle - _prevIdle;
            var totalDiff = (kernel - _prevKernel) + (user - _prevUser);

            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;

            if (totalDiff == 0)
            {
                return 0;
            }

            var busy = totalDiff > idleDiff ? totalDiff - idleDiff : 0;
            return Math.Clamp((double)busy / totalDiff * 100.0, 0, 100);
        }
    }

    private static (double usedGb, double totalGb, double percent) SampleMemory()
    {
        var mem = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref mem) || mem.TotalPhys == 0)
        {
            return (0, 0, 0);
        }

        const double gb = 1024d * 1024d * 1024d;
        var total = mem.TotalPhys / gb;
        var used = (mem.TotalPhys - mem.AvailPhys) / gb;
        var pct = (double)(mem.TotalPhys - mem.AvailPhys) / mem.TotalPhys * 100d;
        return (used, total, pct);
    }

    private static (double usedGb, double totalGb, double percent) SampleSystemDisk()
    {
        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            var drive = new DriveInfo(root);
            if (!drive.IsReady || drive.TotalSize == 0)
            {
                return (0, 0, 0);
            }

            const double gb = 1024d * 1024d * 1024d;
            var total = drive.TotalSize / gb;
            var used = (drive.TotalSize - drive.AvailableFreeSpace) / gb;
            var pct = used / total * 100d;
            return (used, total, pct);
        }
        catch
        {
            return (0, 0, 0);
        }
    }

    private static string ReadForegroundWindowTitle()
    {
        try
        {
            var handle = GetForegroundWindow();
            if (handle == IntPtr.Zero)
            {
                return string.Empty;
            }

            var sb = new StringBuilder(256);
            var len = GetWindowText(handle, sb, sb.Capacity);
            return len > 0 ? sb.ToString() : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string FormatUptime(TimeSpan ts)
    {
        return ts.Days > 0
            ? $"{ts.Days}d {ts.Hours:D2}h {ts.Minutes:D2}m"
            : $"{ts.Hours:D2}h {ts.Minutes:D2}m";
    }
}
