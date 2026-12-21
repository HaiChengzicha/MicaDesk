using System.Globalization;

namespace MicaDesk.Helpers;

public static class FormatHelper
{
    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) return "0 B";
        if (bytes < 1024) return $"{bytes} B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{kb:0.#} KB";
        double mb = kb / 1024.0;
        if (mb < 1024) return $"{mb:0.##} MB";
        double gb = mb / 1024.0;
        return $"{gb:0.##} GB";
    }

    public static string FormatSpeed(double bytesPerSec)
    {
        if (double.IsNaN(bytesPerSec) || double.IsInfinity(bytesPerSec) || bytesPerSec <= 0) return "0 KB/s";
        double kb = bytesPerSec / 1024.0;
        if (kb < 1024) return $"{kb:0.#} KB/s";
        double mb = kb / 1024.0;
        if (mb < 1024) return $"{mb:0.##} MB/s";
        double gb = mb / 1024.0;
        return $"{gb:0.##} GB/s";
    }

    public static string FormatUptime(double uptimeSeconds)
    {
        if (double.IsNaN(uptimeSeconds) || double.IsInfinity(uptimeSeconds) || uptimeSeconds < 60) return "运行 <1分";
        var ts = TimeSpan.FromSeconds(Math.Min(uptimeSeconds, TimeSpan.MaxValue.TotalSeconds - 1));
        if (ts.Days > 0)
        {
            return $"运行 {ts.Days}天 {ts.Hours}时";
        }
        if (ts.Hours > 0)
        {
            return $"运行 {ts.Hours}时 {ts.Minutes}分";
        }
        return $"运行 {ts.Minutes}分";
    }

    public static string FormatRemoteTimestamp(DateTime dt)
    {
        var local = dt.Kind == DateTimeKind.Utc ? dt.ToLocalTime() : dt;
        return local.Year == DateTime.Now.Year
            ? local.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)
            : local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}
