using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using MicaDesk.Models;

namespace MicaDesk.Services;

public sealed record HolidayEntry(DateOnly Date, string Name, bool IsOffDay);

public sealed record UpcomingEventItem(
    string Title,
    DateOnly Date,
    int DaysRemaining,
    bool IsCustomSpecial,
    string CategoryText)
{
    public string DateDisplayText => Date.ToString("MM月dd日", CultureInfo.InvariantCulture);

    public string CountdownBadgeText => DaysRemaining == 0 ? "今天" : $"剩 {DaysRemaining} 天";

    public bool IsToday => DaysRemaining == 0;
}

public sealed class HolidayService
{
    private static readonly HttpClient Http = CreateHttpClient();
    private static readonly TimeSpan CacheTtl = TimeSpan.FromDays(30);
    private readonly object _cacheLock = new();

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(10) };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(8)
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "MicaDesk/2.0");
        return client;
    }

    public async Task<List<UpcomingEventItem>> GetUpcomingEventsAsync(
        DateOnly today,
        IReadOnlyList<SpecialDateItem> customDates,
        int maxCount,
        CancellationToken ct)
    {
        var candidates = new List<UpcomingEventItem>();

        // 1. Custom special dates (birthdays / anniversaries)
        foreach (var custom in customDates)
        {
            var next = custom.GetNextOccurrence(today);
            if (next.HasValue)
            {
                candidates.Add(new UpcomingEventItem(
                    custom.Title,
                    next.Value,
                    next.Value.DayNumber - today.DayNumber,
                    IsCustomSpecial: true,
                    CategoryText: string.IsNullOrWhiteSpace(custom.Category) ? "纪念日" : custom.Category));
            }
        }

        // 2. Legal holidays for current & next year (fetch concurrently)
        var yearTasks = await Task.WhenAll(
            GetYearHolidaysAsync(today.Year, ct),
            GetYearHolidaysAsync(today.Year + 1, ct)).ConfigureAwait(false);
        var thisYear = yearTasks[0];
        var nextYear = yearTasks[1];

        var seenFestivalKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in thisYear.Concat(nextYear)
                     .Where(h => h.IsOffDay && h.Date >= today)
                     .OrderBy(h => h.Date))
        {
            string normalizedName = NormalizeFestivalName(entry.Name);
            string key = $"{entry.Date.Year}:{normalizedName}";
            if (!seenFestivalKeys.Add(key))
            {
                // Keep only the first day of each multi-day holiday block
                continue;
            }

            candidates.Add(new UpcomingEventItem(
                normalizedName,
                entry.Date,
                entry.Date.DayNumber - today.DayNumber,
                IsCustomSpecial: false,
                CategoryText: "节假日"));
        }

        return candidates
            .OrderBy(e => e.DaysRemaining)
            .ThenByDescending(e => e.IsCustomSpecial)
            .Take(Math.Max(1, maxCount))
            .ToList();
    }

    public void ClearCacheForYear(int year)
    {
        lock (_cacheLock)
        {
            try
            {
                string cachePath = Path.Combine(AppSettings.AppDataDirectory, $"holidays_{year}.json");
                if (File.Exists(cachePath))
                {
                    File.Delete(cachePath);
                }
            }
            catch
            {
                // Ignore IO errors when clearing holiday cache
            }
        }
    }

    public async Task<List<HolidayEntry>> GetYearHolidaysAsync(int year, CancellationToken ct)
    {
        var (list, _) = await GetYearHolidaysCoreAsync(year, forceOnline: false, ct).ConfigureAwait(false);
        return list;
    }

    public async Task<(List<HolidayEntry> Entries, bool UpdatedFromOnline)> RefreshYearHolidaysOnlineAsync(int year, CancellationToken ct)
    {
        return await GetYearHolidaysCoreAsync(year, forceOnline: true, ct).ConfigureAwait(false);
    }

    private async Task<(List<HolidayEntry> Entries, bool UpdatedFromOnline)> GetYearHolidaysCoreAsync(int year, bool forceOnline, CancellationToken ct)
    {
        Directory.CreateDirectory(AppSettings.AppDataDirectory);
        string cachePath = Path.Combine(AppSettings.AppDataDirectory, $"holidays_{year}.json");

        if (!forceOnline)
        {
            // Fresh cache hit
            var fresh = TryReadCache(cachePath, requireFresh: true);
            if (fresh is { Count: > 0 })
            {
                return (fresh, false);
            }
        }

        // Primary online source: timor.tech, fallback: holiday-cn
        var online = await TryFetchTimorAsync(year, ct).ConfigureAwait(false)
            ?? await TryFetchHolidayCnAsync(year, ct).ConfigureAwait(false);

        if (online is { Count: > 0 })
        {
            lock (_cacheLock)
            {
                try
                {
                    var tmp = cachePath + ".tmp";
                    File.WriteAllText(tmp, JsonSerializer.Serialize(online));
                    File.Move(tmp, cachePath, overwrite: true);
                }
                catch { }
            }
            return (online, true);
        }

        // Stale cache fallback (preserve valid cache even when forced online refresh fails)
        var stale = TryReadCache(cachePath, requireFresh: false);
        if (stale is { Count: > 0 })
        {
            return (stale, false);
        }

        // Built-in offline fallback
        return (GetBuiltInFallback(year), false);
    }

    private List<HolidayEntry>? TryReadCache(string cachePath, bool requireFresh)
    {
        lock (_cacheLock)
        {
            try
            {
                if (!File.Exists(cachePath)) return null;
                if (requireFresh && (DateTime.UtcNow - File.GetLastWriteTimeUtc(cachePath)) >= CacheTtl)
                {
                    return null;
                }
                var cached = JsonSerializer.Deserialize<List<HolidayEntry>>(File.ReadAllText(cachePath));
                return cached is { Count: > 0 } ? cached : null;
            }
            catch
            {
                return null;
            }
        }
    }

    private static async Task<List<HolidayEntry>?> TryFetchTimorAsync(int year, CancellationToken ct)
    {
        try
        {
            string url = $"https://timor.tech/api/holiday/year/{year}";
            using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("holiday", out var holidayObj) ||
                holidayObj.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var list = new List<HolidayEntry>();
            foreach (var prop in holidayObj.EnumerateObject())
            {
                var val = prop.Value;
                if (val.TryGetProperty("date", out var dateEl) &&
                    DateOnly.TryParseExact(dateEl.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                {
                    string name = val.TryGetProperty("name", out var nameEl) ? (nameEl.GetString() ?? "节假日") : "节假日";
                    bool isOff = val.TryGetProperty("holiday", out var offEl) && offEl.ValueKind == JsonValueKind.True;
                    list.Add(new HolidayEntry(date, name, isOff));
                }
            }

            return list.Count > 0 ? list : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<List<HolidayEntry>?> TryFetchHolidayCnAsync(int year, CancellationToken ct)
    {
        try
        {
            string url = $"https://cdn.jsdelivr.net/gh/NateScarlet/holiday-cn@master/{year}.json";
            using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("days", out var daysArr) ||
                daysArr.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var list = new List<HolidayEntry>();
            foreach (var el in daysArr.EnumerateArray())
            {
                if (el.TryGetProperty("date", out var dateEl) &&
                    DateOnly.TryParseExact(dateEl.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                {
                    string name = el.TryGetProperty("name", out var nameEl) ? (nameEl.GetString() ?? "节假日") : "节假日";
                    bool isOff = el.TryGetProperty("isOffDay", out var offEl) && offEl.ValueKind == JsonValueKind.True;
                    list.Add(new HolidayEntry(date, name, isOff));
                }
            }

            return list.Count > 0 ? list : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static string NormalizeFestivalName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "节假日";
        string cleaned = raw.Trim();
        int paren = cleaned.IndexOf('(');
        if (paren > 0) cleaned = cleaned[..paren].Trim();
        int cnParen = cleaned.IndexOf('（');
        if (cnParen > 0) cleaned = cleaned[..cnParen].Trim();
        return cleaned;
    }

    private static List<HolidayEntry> GetBuiltInFallback(int year)
    {
        return year switch
        {
            2026 =>
            [
                new(new DateOnly(2026, 1, 1), "元旦", true),
                new(new DateOnly(2026, 2, 17), "春节", true),
                new(new DateOnly(2026, 4, 5), "清明节", true),
                new(new DateOnly(2026, 5, 1), "劳动节", true),
                new(new DateOnly(2026, 6, 19), "端午节", true),
                new(new DateOnly(2026, 9, 25), "中秋节", true),
                new(new DateOnly(2026, 10, 1), "国庆节", true)
            ],
            2027 =>
            [
                new(new DateOnly(2027, 1, 1), "元旦", true),
                new(new DateOnly(2027, 2, 6), "春节", true),
                new(new DateOnly(2027, 4, 5), "清明节", true),
                new(new DateOnly(2027, 5, 1), "劳动节", true),
                new(new DateOnly(2027, 6, 9), "端午节", true),
                new(new DateOnly(2027, 9, 15), "中秋节", true),
                new(new DateOnly(2027, 10, 1), "国庆节", true)
            ],
            _ =>
            [
                new(new DateOnly(year, 1, 1), "元旦", true),
                new(new DateOnly(year, 5, 1), "劳动节", true),
                new(new DateOnly(year, 10, 1), "国庆节", true)
            ]
        };
    }
}
