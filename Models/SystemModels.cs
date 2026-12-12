namespace TabDeck.Models;

public sealed class SystemTelemetry
{
    public double CpuPercent { get; set; }
    public double MemoryUsedGb { get; set; }
    public double MemoryTotalGb { get; set; }
    public double MemoryPercent { get; set; }
    public double DiskUsedGb { get; set; }
    public double DiskTotalGb { get; set; }
    public double DiskPercent { get; set; }
    public string Uptime { get; set; } = string.Empty;
    public string MachineName { get; set; } = Environment.MachineName;
    public string ActiveWindowTitle { get; set; } = string.Empty;
    public AudioState Audio { get; set; } = new();
    public List<string> LanUrls { get; set; } = [];
    public DateTimeOffset Timestamp { get; set; }
}

public sealed class AudioState
{
    public int Volume { get; set; }
    public bool IsMuted { get; set; }
}

public sealed class VolumeRequest
{
    public int Level { get; set; }
}

public sealed class MuteRequest
{
    public bool? Muted { get; set; }
}
