using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net;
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
    private static readonly TimeSpan CompleteCacheTtl = TimeSpan.FromDays(30);
    private static readonly TimeSpan PartialCacheTtl = TimeSpan.FromHours(24);
    private static readonly TimeSpan FallbackNotPublishedTtl = TimeSpan.FromHours(24);
    private static readonly TimeSpan NetworkFailureCooldown = TimeSpan.FromMinutes(15);

    private readonly object _cacheLock = new();
    private readonly ConcurrentDictionary<int, SemaphoreSlim> _yearLocks = new();
    private readonly ConcurrentDictionary<int, DateTime> _networkFailureCooldowns = new();

    private enum HolidayCacheStatus
    {
        Complete = 0,
        Partial = 1,
        FallbackNotPublished = 2
    }

    private sealed record HolidayCacheEnvelope(
        DateTime FetchedAtUtc,
        HolidayCacheStatus Status,
        List<HolidayEntry> Entries);

    private enum FetchStatus
    {
        Success,
        NotPublished,
        Failed
    }

    private readonly record struct OnlineFetchResult(FetchStatus Status, List<HolidayEntry>? Entries);

    private sealed record HolidayBlock(string Name, DateOnly StartDate, DateOnly EndDate);

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(10) };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(5)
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
        int limit = Math.Max(1, maxCount);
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

        // 2. Legal holidays: group multi-day blocks before filtering by today so ongoing holidays
        //    do not masquerade as "today", and only query next year lazily when needed.
        List<HolidayEntry> thisYear = [];
        List<HolidayEntry> nextYear = [];
        List<HolidayBlock> upcomingBlocks = [];
        try
        {
            thisYear = await GetYearHolidaysAsync(today.Year, ct).ConfigureAwait(false);
            upcomingBlocks = BuildHolidayBlocks(thisYear)
                .Where(b => b.StartDate >= today)
                .ToList();

            if (upcomingBlocks.Count < limit)
            {
                nextYear = await GetYearHolidaysAsync(today.Year + 1, ct).ConfigureAwait(false);
                upcomingBlocks = BuildHolidayBlocks(thisYear.Concat(nextYear))
                    .Where(b => b.StartDate >= today)
                    .ToList();
            }
        }
        catch (OperationCanceledException)
        {
            // Timed out: still return custom special dates (and any already-loaded blocks)
        }

        foreach (var block in upcomingBlocks)
        {
            candidates.Add(new UpcomingEventItem(
                block.Name,
                block.StartDate,
                block.StartDate.DayNumber - today.DayNumber,
                IsCustomSpecial: false,
                CategoryText: "节假日"));
        }

        return candidates
            .OrderBy(e => e.DaysRemaining)
            .ThenByDescending(e => e.IsCustomSpecial)
            .Take(limit)
            .ToList();
    }

    public void ClearCacheForYear(int year)
    {
        _networkFailureCooldowns.TryRemove(year, out _);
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
        var yearLock = _yearLocks.GetOrAdd(year, _ => new SemaphoreSlim(1, 1));
        await yearLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(AppSettings.AppDataDirectory);
            string cachePath = Path.Combine(AppSettings.AppDataDirectory, $"holidays_{year}.json");
            var cached = TryReadCacheEnvelope(cachePath);
            var nowUtc = DateTime.UtcNow;

            if (!forceOnline)
            {
                if (cached != null && IsCacheFresh(cached, nowUtc))
                {
                    return (cached.Entries, false);
                }

                if (_networkFailureCooldowns.TryGetValue(year, out var retryAfterUtc) && nowUtc < retryAfterUtc)
                {
                    return (cached?.Entries ?? GetBuiltInFallback(year), false);
                }
            }

            // Primary online source: timor.tech; fallback: holiday-cn
            var timor = await TryFetchTimorAsync(year, ct).ConfigureAwait(false);
            List<HolidayEntry>? bestOnline;
            OnlineFetchResult holidayCn = default;

            if (timor.Status == FetchStatus.Success &&
                timor.Entries is { Count: > 0 } timorEntries &&
                IsLikelyCompleteYearSchedule(timorEntries))
            {
                bestOnline = timorEntries;
            }
            else
            {
                holidayCn = await TryFetchHolidayCnAsync(year, ct).ConfigureAwait(false);
                bestOnline = SelectBetterOnlineResult(timor.Entries, holidayCn.Entries);
            }

            if (bestOnline is { Count: > 0 })
            {
                _networkFailureCooldowns.TryRemove(year, out _);
                var status = IsLikelyCompleteYearSchedule(bestOnline)
                    ? HolidayCacheStatus.Complete
                    : HolidayCacheStatus.Partial;

                // Protect an existing complete cache from being downgraded to partial data on background refresh
                if (!forceOnline &&
                    cached is { Status: HolidayCacheStatus.Complete, Entries.Count: > 0 } &&
                    status == HolidayCacheStatus.Partial)
                {
                    _networkFailureCooldowns[year] = DateTime.UtcNow + PartialCacheTtl;
                    return (cached.Entries, false);
                }

                WriteCacheEnvelope(cachePath, new HolidayCacheEnvelope(DateTime.UtcNow, status, bestOnline));
                return (bestOnline, true);
            }

            bool confirmedNotPublished =
                timor.Status == FetchStatus.NotPublished &&
                holidayCn.Status == FetchStatus.NotPublished;

            if (cached is { Status: HolidayCacheStatus.Complete or HolidayCacheStatus.Partial, Entries.Count: > 0 })
            {
                _networkFailureCooldowns[year] = DateTime.UtcNow +
                    (confirmedNotPublished ? FallbackNotPublishedTtl : NetworkFailureCooldown);
                return (cached.Entries, false);
            }

            if (confirmedNotPublished)
            {
                _networkFailureCooldowns.TryRemove(year, out _);
                var fallback = GetBuiltInFallback(year);
                WriteCacheEnvelope(
                    cachePath,
                    new HolidayCacheEnvelope(DateTime.UtcNow, HolidayCacheStatus.FallbackNotPublished, fallback));
                return (fallback, false);
            }

            // Transient network/timeout error: apply in-memory cooldown so repeated refreshes don't stall
            _networkFailureCooldowns[year] = DateTime.UtcNow + NetworkFailureCooldown;
            return (cached?.Entries ?? GetBuiltInFallback(year), false);
        }
        finally
        {
            yearLock.Release();
        }
    }

    private HolidayCacheEnvelope? TryReadCacheEnvelope(string cachePath)
    {
        lock (_cacheLock)
        {
            try
            {
                if (!File.Exists(cachePath)) return null;
                string raw = File.ReadAllText(cachePath).Trim();
                if (raw.Length == 0) return null;

                if (raw.StartsWith('['))
                {
                    // Legacy plain JSON array format
                    var legacyEntries = JsonSerializer.Deserialize<List<HolidayEntry>>(raw);
                    if (legacyEntries is not { Count: > 0 }) return null;
                    var status = IsLikelyCompleteYearSchedule(legacyEntries)
                        ? HolidayCacheStatus.Complete
                        : HolidayCacheStatus.Partial;
                    return new HolidayCacheEnvelope(File.GetLastWriteTimeUtc(cachePath), status, legacyEntries);
                }

                if (raw.StartsWith('{'))
                {
                    var envelope = JsonSerializer.Deserialize<HolidayCacheEnvelope>(raw);
                    return envelope is { Entries.Count: > 0 } ? envelope : null;
                }

                return null;
            }
            catch
            {
                return null;
            }
        }
    }

    private void WriteCacheEnvelope(string cachePath, HolidayCacheEnvelope envelope)
    {
        lock (_cacheLock)
        {
            try
            {
                var tmp = cachePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(envelope));
                File.Move(tmp, cachePath, overwrite: true);
            }
            catch
            {
                // Ignore IO errors when writing holiday cache
            }
        }
    }

    private static bool IsCacheFresh(HolidayCacheEnvelope envelope, DateTime nowUtc)
    {
        var ttl = envelope.Status switch
        {
            HolidayCacheStatus.Complete => CompleteCacheTtl,
            HolidayCacheStatus.Partial => PartialCacheTtl,
            _ => FallbackNotPublishedTtl
        };

        return (nowUtc - envelope.FetchedAtUtc) < ttl;
    }

    private static bool IsLikelyCompleteYearSchedule(IReadOnlyList<HolidayEntry> entries)
    {
        int offDayCount = 0;
        bool hasJanOffDay = false;
        bool hasOctOffDay = false;
        var offFestivals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in entries)
        {
            if (!entry.IsOffDay) continue;
            offDayCount++;
            if (entry.Date.Month == 1) hasJanOffDay = true;
            if (entry.Date.Month >= 10) hasOctOffDay = true;
            offFestivals.Add(NormalizeFestivalName(entry.Name));
        }

        return offDayCount >= 11 && offFestivals.Count >= 6 && hasJanOffDay && hasOctOffDay;
    }

    private static List<HolidayEntry>? SelectBetterOnlineResult(
        List<HolidayEntry>? first,
        List<HolidayEntry>? second)
    {
        bool firstValid = first is { Count: > 0 };
        bool secondValid = second is { Count: > 0 };
        if (!firstValid && !secondValid) return null;
        if (firstValid && !secondValid) return first;
        if (!firstValid) return second;

        bool firstComplete = IsLikelyCompleteYearSchedule(first!);
        bool secondComplete = IsLikelyCompleteYearSchedule(second!);
        if (firstComplete != secondComplete)
        {
            return firstComplete ? first : second;
        }

        return second!.Count > first!.Count ? second : first;
    }

    private static List<HolidayBlock> BuildHolidayBlocks(IEnumerable<HolidayEntry> entries)
    {
        var offDays = entries
            .Where(h => h.IsOffDay)
            .GroupBy(h => h.Date)
            .Select(g => g.First())
            .OrderBy(h => h.Date);

        var blocks = new List<HolidayBlock>();
        foreach (var entry in offDays)
        {
            string name = NormalizeFestivalName(entry.Name);
            if (blocks.Count > 0)
            {
                var prev = blocks[^1];
                if (string.Equals(prev.Name, name, StringComparison.OrdinalIgnoreCase) &&
                    entry.Date.DayNumber - prev.EndDate.DayNumber <= 2)
                {
                    blocks[^1] = prev with { EndDate = entry.Date };
                    continue;
                }
            }

            blocks.Add(new HolidayBlock(name, entry.Date, entry.Date));
        }

        return blocks;
    }

    private static async Task<OnlineFetchResult> TryFetchTimorAsync(int year, CancellationToken ct)
    {
        try
        {
            string url = $"https://timor.tech/api/holiday/year/{year}";
            using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                return new OnlineFetchResult(FetchStatus.NotPublished, null);
            }
            if (!resp.IsSuccessStatusCode)
            {
                return new OnlineFetchResult(FetchStatus.Failed, null);
            }

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("holiday", out var holidayObj))
            {
                return new OnlineFetchResult(FetchStatus.NotPublished, null);
            }
            if (holidayObj.ValueKind == JsonValueKind.Null)
            {
                return new OnlineFetchResult(FetchStatus.NotPublished, null);
            }
            if (holidayObj.ValueKind != JsonValueKind.Object)
            {
                return new OnlineFetchResult(FetchStatus.Failed, null);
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

            return list.Count > 0
                ? new OnlineFetchResult(FetchStatus.Success, list)
                : new OnlineFetchResult(FetchStatus.NotPublished, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return new OnlineFetchResult(FetchStatus.Failed, null);
        }
    }

    private static async Task<OnlineFetchResult> TryFetchHolidayCnAsync(int year, CancellationToken ct)
    {
        try
        {
            string url = $"https://cdn.jsdelivr.net/gh/NateScarlet/holiday-cn@master/{year}.json";
            using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                return new OnlineFetchResult(FetchStatus.NotPublished, null);
            }
            if (!resp.IsSuccessStatusCode)
            {
                return new OnlineFetchResult(FetchStatus.Failed, null);
            }

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("days", out var daysArr) ||
                daysArr.ValueKind != JsonValueKind.Array)
            {
                return new OnlineFetchResult(FetchStatus.Failed, null);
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

            return list.Count > 0
                ? new OnlineFetchResult(FetchStatus.Success, list)
                : new OnlineFetchResult(FetchStatus.NotPublished, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return new OnlineFetchResult(FetchStatus.Failed, null);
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
