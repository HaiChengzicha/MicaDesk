using MicaDesk.Helpers;

namespace MicaDesk.Models;

public sealed class ServerMetrics
{
    public double CpuPercent { get; init; }
    public int CpuCores { get; init; }

    public double MemUsedGb { get; init; }
    public double MemTotalGb { get; init; }
    public double MemPercent => MemTotalGb > 0 ? Math.Clamp(MemUsedGb / MemTotalGb * 100.0, 0, 100) : 0;

    public double DiskUsedGb { get; init; }
    public double DiskTotalGb { get; init; }
    public double DiskPercent => DiskTotalGb > 0 ? Math.Clamp(DiskUsedGb / DiskTotalGb * 100.0, 0, 100) : 0;

    public double LoadAvg1m { get; init; }
    public double NetTxBytesPerSec { get; init; }
    public double NetRxBytesPerSec { get; init; }

    public double UptimeSeconds { get; init; }
    public int LatencyMs { get; init; }

    public string UptimeText => FormatHelper.FormatUptime(UptimeSeconds);
    public string NetTxText => FormatHelper.FormatSpeed(NetTxBytesPerSec);
    public string NetRxText => FormatHelper.FormatSpeed(NetRxBytesPerSec);
}
