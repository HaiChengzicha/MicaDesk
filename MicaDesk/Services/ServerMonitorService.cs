using System.Globalization;
using MicaDesk.Models;

namespace MicaDesk.Services;

public sealed class ServerMonitorService
{
    private const string CompositeProbeCommand =
        "echo __STAT__; head -n 1 /proc/stat; " +
        "echo __MEM__; grep -E '^(MemTotal|MemAvailable|MemFree|Buffers|Cached):' /proc/meminfo; " +
        "echo __DISK__; df -Pk / | tail -n 1; " +
        "echo __LOAD__; cat /proc/loadavg; " +
        "echo __NET__; cat /proc/net/dev; " +
        "echo __UP__; cat /proc/uptime; " +
        "echo __CPU__; nproc 2>/dev/null || grep -c ^processor /proc/cpuinfo";

    private readonly SshConnectionService _sshService;

    private readonly object _baselineLock = new();
    private int _epoch;
    private bool _hasPrevSample;
    private ulong _prevCpuTotal;
    private ulong _prevCpuIdle;
    private ulong _prevNetRx;
    private ulong _prevNetTx;
    private long _prevSampleTimestamp;

    public ServerMonitorService(SshConnectionService sshService)
    {
        _sshService = sshService;
    }

    public void ResetBaselines()
    {
        lock (_baselineLock)
        {
            _epoch++;
            _hasPrevSample = false;
        }
    }

    public async Task<ServerMetrics> SampleAsync(CancellationToken ct)
    {
        int startEpoch;
        lock (_baselineLock)
        {
            startEpoch = _epoch;
        }

        var (output, latencyMs) = await _sshService
            .RunCommandWithReconnectAsync(CompositeProbeCommand, ct)
            .ConfigureAwait(false);

        long nowTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
        var sections = SplitSections(output);

        // 1. CPU ticks
        var (cpuTotal, cpuIdle) = ParseCpuStat(sections.GetValueOrDefault("__STAT__", string.Empty));
        var (memUsedGb, memTotalGb) = ParseMemInfo(sections.GetValueOrDefault("__MEM__", string.Empty));
        var (diskUsedGb, diskTotalGb) = ParseDiskDf(sections.GetValueOrDefault("__DISK__", string.Empty));
        double load1m = ParseLoadAvg(sections.GetValueOrDefault("__LOAD__", string.Empty));
        var (netRx, netTx) = ParseNetDev(sections.GetValueOrDefault("__NET__", string.Empty));
        double uptimeSec = ParseUptime(sections.GetValueOrDefault("__UP__", string.Empty));
        int cpuCores = ParseCpuCores(sections.GetValueOrDefault("__CPU__", string.Empty));

        double cpuPercent = 0;
        double rxRate = 0;
        double txRate = 0;

        lock (_baselineLock)
        {
            if (startEpoch == _epoch)
            {
                if (_hasPrevSample && cpuTotal > _prevCpuTotal)
                {
                    ulong totalDelta = cpuTotal - _prevCpuTotal;
                    ulong idleDelta = cpuIdle >= _prevCpuIdle ? cpuIdle - _prevCpuIdle : 0;
                    cpuPercent = Math.Clamp((1.0 - (double)idleDelta / totalDelta) * 100.0, 0, 100);
                }

                if (_hasPrevSample)
                {
                    double elapsedSec = System.Diagnostics.Stopwatch.GetElapsedTime(_prevSampleTimestamp, nowTimestamp).TotalSeconds;
                    if (elapsedSec > 0.2)
                    {
                        if (netRx >= _prevNetRx) rxRate = (netRx - _prevNetRx) / elapsedSec;
                        if (netTx >= _prevNetTx) txRate = (netTx - _prevNetTx) / elapsedSec;
                    }
                }

                _prevCpuTotal = cpuTotal;
                _prevCpuIdle = cpuIdle;
                _prevNetRx = netRx;
                _prevNetTx = netTx;
                _prevSampleTimestamp = nowTimestamp;
                _hasPrevSample = true;
            }
        }

        return new ServerMetrics
        {
            CpuPercent = cpuPercent,
            CpuCores = cpuCores,
            MemUsedGb = memUsedGb,
            MemTotalGb = memTotalGb,
            DiskUsedGb = diskUsedGb,
            DiskTotalGb = diskTotalGb,
            LoadAvg1m = load1m,
            NetRxBytesPerSec = rxRate,
            NetTxBytesPerSec = txRate,
            UptimeSeconds = uptimeSec,
            LatencyMs = latencyMs
        };
    }

    private static readonly HashSet<string> KnownSections = new(StringComparer.Ordinal)
    {
        "__STAT__", "__MEM__", "__DISK__", "__LOAD__", "__NET__", "__UP__", "__CPU__"
    };

    private static Dictionary<string, string> SplitSections(string raw)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        string? currentKey = null;
        var lines = raw.Replace("\r\n", "\n").Split('\n');
        var buffer = new List<string>();

        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (KnownSections.Contains(trimmed))
            {
                if (currentKey != null)
                {
                    map[currentKey] = string.Join('\n', buffer);
                }
                currentKey = trimmed;
                buffer.Clear();
            }
            else if (currentKey != null)
            {
                buffer.Add(line);
            }
        }

        if (currentKey != null)
        {
            map[currentKey] = string.Join('\n', buffer);
        }

        return map;
    }

    private static (ulong Total, ulong Idle) ParseCpuStat(string text)
    {
        var parts = text.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 5 || !parts[0].StartsWith("cpu", StringComparison.Ordinal))
        {
            return (0, 0);
        }

        ulong total = 0;
        ulong idle = 0;
        // Exclude guest/guest_nice (cols 9+) which Linux already includes in user/nice
        int maxCols = Math.Min(parts.Length, 9);
        for (int i = 1; i < maxCols; i++)
        {
            if (ulong.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong v))
            {
                total += v;
                // index 4 = idle, index 5 = iowait
                if (i is 4 or 5)
                {
                    idle += v;
                }
            }
        }

        return (total, idle);
    }

    private static (double UsedGb, double TotalGb) ParseMemInfo(string text)
    {
        long memTotalKb = 0;
        long memAvailKb = -1;
        long memFreeKb = 0;
        long buffersKb = 0;
        long cachedKb = 0;

        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || !long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long kb))
            {
                continue;
            }

            switch (parts[0])
            {
                case "MemTotal:": memTotalKb = kb; break;
                case "MemAvailable:": memAvailKb = kb; break;
                case "MemFree:": memFreeKb = kb; break;
                case "Buffers:": buffersKb = kb; break;
                case "Cached:": cachedKb = kb; break;
            }
        }

        if (memTotalKb <= 0)
        {
            return (0, 0);
        }

        long availableKb = memAvailKb >= 0 ? memAvailKb : (memFreeKb + buffersKb + cachedKb);
        long usedKb = Math.Max(0, memTotalKb - availableKb);
        const double kbPerGb = 1024.0 * 1024.0;
        return (usedKb / kbPerGb, memTotalKb / kbPerGb);
    }

    private static (double UsedGb, double TotalGb) ParseDiskDf(string text)
    {
        var parts = text.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 4 &&
            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double totalKb) &&
            double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double usedKb))
        {
            const double kbPerGb = 1024.0 * 1024.0;
            return (usedKb / kbPerGb, totalKb / kbPerGb);
        }

        return (0, 0);
    }

    private static double ParseLoadAvg(string text)
    {
        var parts = text.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 1 &&
            double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double load))
        {
            return load;
        }
        return 0;
    }

    private static (ulong RxBytes, ulong TxBytes) ParseNetDev(string text)
    {
        ulong rxTotal = 0;
        ulong txTotal = 0;

        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;

            string iface = line[..colon].Trim();
            if (iface.Equals("lo", StringComparison.OrdinalIgnoreCase) ||
                iface.StartsWith("docker", StringComparison.OrdinalIgnoreCase) ||
                iface.StartsWith("veth", StringComparison.OrdinalIgnoreCase) ||
                iface.StartsWith("br-", StringComparison.OrdinalIgnoreCase) ||
                iface.StartsWith("virbr", StringComparison.OrdinalIgnoreCase) ||
                iface.StartsWith("tun", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var cols = line[(colon + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (cols.Length >= 9 &&
                ulong.TryParse(cols[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong rx) &&
                ulong.TryParse(cols[8], NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong tx))
            {
                rxTotal += rx;
                txTotal += tx;
            }
        }

        return (rxTotal, txTotal);
    }

    private static double ParseUptime(string text)
    {
        var parts = text.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 1 &&
            double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double sec))
        {
            return sec;
        }
        return 0;
    }

    private static int ParseCpuCores(string text)
    {
        if (int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int cores) && cores > 0)
        {
            return cores;
        }
        return 1;
    }
}
