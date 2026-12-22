using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Win32;

namespace MicaDesk.Services;

public sealed record LocalNetworkSnapshot(
    string NetworkLabel,
    string LocalIp,
    bool IsWifi,
    bool IsProxyEnabled,
    bool IsConnected);

public sealed record PublicNetworkInfo(
    string PublicIp,
    string LocationText,
    double? Lat,
    double? Lon,
    string CityName);

public enum WeatherSceneType
{
    None,
    SunnyDay,
    ClearNight,
    Cloudy,
    Overcast,
    Drizzle,
    Rain,
    Thunderstorm,
    Snow,
    Fog
}

public sealed record WeatherSnapshot(
    double TempC,
    double ApparentC,
    double MaxC,
    double MinC,
    string ConditionText,
    string IconSymbolName,
    string CityName,
    bool IsDay,
    WeatherSceneType SceneType);

public sealed class DesktopInfoService
{
    private static readonly HttpClient Http = CreateHttpClient();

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

    public Task<LocalNetworkSnapshot> GetLocalNetworkSnapshotAsync(CancellationToken ct)
    {
        return Task.Run(async () =>
        {
            bool proxyEnabled = ReadSystemProxyEnabled();

            List<(NetworkInterface Nic, bool HasGateway, string? Ipv4)> candidates;
            try
            {
                candidates = NetworkInterface.GetAllNetworkInterfaces()
                    .Where(nic => nic.OperationalStatus == OperationalStatus.Up &&
                                  nic.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                                  nic.NetworkInterfaceType != NetworkInterfaceType.Tunnel &&
                                  !IsVirtualAdapter(nic))
                    .Select(nic =>
                    {
                        var props = nic.GetIPProperties();
                        bool hasGateway = props.GatewayAddresses.Any(g =>
                            g.Address.AddressFamily == AddressFamily.InterNetwork &&
                            !g.Address.ToString().Equals("0.0.0.0", StringComparison.Ordinal));
                        var ipv4 = props.UnicastAddresses
                            .FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork)
                            ?.Address.ToString();
                        return (Nic: nic, HasGateway: hasGateway, Ipv4: ipv4);
                    })
                    .Where(x => !string.IsNullOrEmpty(x.Ipv4))
                    .OrderByDescending(x => x.HasGateway)
                    .ThenByDescending(x => x.Nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet)
                    .ThenByDescending(x => x.Nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                    .ToList();
            }
            catch (NetworkInformationException)
            {
                return new LocalNetworkSnapshot("未连接网络", "--", false, proxyEnabled, false);
            }

            if (candidates.Count == 0)
            {
                return new LocalNetworkSnapshot("未连接网络", "--", false, proxyEnabled, false);
            }

            var primary = candidates[0];
            bool isWifi = primary.Nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
            string label;

            if (isWifi)
            {
                string? ssid = await TryReadWifiSsidAsync(ct).ConfigureAwait(false);
                label = string.IsNullOrWhiteSpace(ssid) ? "Wi-Fi" : $"Wi-Fi · {ssid}";
            }
            else if (primary.Nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet)
            {
                label = "以太网";
            }
            else
            {
                label = primary.Nic.Name;
            }

            return new LocalNetworkSnapshot(label, primary.Ipv4!, isWifi, proxyEnabled, true);
        }, ct);
    }

    public async Task<PublicNetworkInfo?> FetchPublicIpAndGeoAsync(CancellationToken ct)
    {
        return await TryFetchIpSbAsync(ct).ConfigureAwait(false)
            ?? await TryFetchIpWhoIsAsync(ct).ConfigureAwait(false)
            ?? await TryFetchIpApiAsync(ct).ConfigureAwait(false);
    }

    private sealed record GeoCandidate(
        long Id,
        string Name,
        string Admin1,
        string Admin2,
        string Admin3,
        double Lat,
        double Lon,
        long Population,
        string FeatureCode);

    private sealed record GeoQueryPlan(
        string Query,
        string[] ParentHints,
        char? DistrictSuffix,
        bool IsDistrictQuery);

    public async Task<(double Lat, double Lon, string ResolvedName, string AdminText)?> GeocodeCityAsync(string cityName, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(cityName)) return null;
        string trimmed = cityName.Trim();
        try
        {
            var plans = BuildGeoQueryPlans(trimmed, out string? fallbackParentCity);
            var uniqueQueries = plans
                .Select(p => p.Query)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var queryTasks = uniqueQueries.Select(async q => (Query: q, Items: await QueryGeocodingCandidatesAsync(q, ct).ConfigureAwait(false)));
            var queryResults = await Task.WhenAll(queryTasks).ConfigureAwait(false);
            var resultMap = queryResults.ToDictionary(x => x.Query, x => x.Items, StringComparer.OrdinalIgnoreCase);

            var scored = new List<(GeoCandidate Candidate, GeoQueryPlan Plan, bool ParentMatched)>();
            foreach (var plan in plans)
            {
                if (!resultMap.TryGetValue(plan.Query, out var items)) continue;
                foreach (var item in items)
                {
                    bool parentMatched = plan.ParentHints.Length > 0 && MatchesAllParentHints(item, plan.ParentHints);
                    // When a query explicitly specifies a parent city/province (e.g. "佛山顺德区"),
                    // reject candidates from unrelated regions.
                    if (plan.ParentHints.Length > 0 && !parentMatched) continue;
                    scored.Add((item, plan, parentMatched));
                }
            }

            if (scored.Count == 0 && !string.IsNullOrWhiteSpace(fallbackParentCity))
            {
                // District not indexed by Open-Meteo (e.g. some urban districts): fall back to parent city
                return await GeocodeCityAsync(fallbackParentCity, ct).ConfigureAwait(false);
            }

            if (scored.Count == 0) return null;

            string cityWithSuffix = trimmed + "市";
            var bestEntry = scored
                .GroupBy(x => x.Candidate.Id != 0 ? $"id:{x.Candidate.Id}" : $"{x.Candidate.Lat:0.####},{x.Candidate.Lon:0.####}")
                .Select(g => g.OrderByDescending(x => x.ParentMatched).First())
                .OrderByDescending(x => x.ParentMatched)
                .ThenByDescending(x => IsPopulatedOrAdminFeature(x.Candidate.FeatureCode))
                .ThenByDescending(x => x.Plan.IsDistrictQuery
                    ? GetDistrictFeatureRank(x.Candidate.FeatureCode, x.Candidate.Population)
                    : (x.Candidate.Population >= 100_000 ? 10 : 0) + GetGeoFeatureRank(x.Candidate.FeatureCode, x.Candidate.Population))
                .ThenByDescending(x => x.Candidate.Population)
                .ThenByDescending(x => string.Equals(x.Candidate.Name, x.Plan.Query, StringComparison.OrdinalIgnoreCase) ||
                                       string.Equals(x.Candidate.Name, trimmed, StringComparison.OrdinalIgnoreCase) ||
                                       string.Equals(x.Candidate.Name, cityWithSuffix, StringComparison.OrdinalIgnoreCase))
                .First();

            var best = bestEntry.Candidate;
            string resolvedName = FormatResolvedPlaceName(best, bestEntry.Plan);
            return (best.Lat, best.Lon, resolvedName, best.Admin1);
        }
        catch
        {
            return null;
        }
    }

    private static List<GeoQueryPlan> BuildGeoQueryPlans(string input, out string? fallbackParentCity)
    {
        fallbackParentCity = null;
        var plans = new List<GeoQueryPlan>();

        // 1. Separated tokens: e.g. "广东 佛山 顺德区" / "佛山·顺德区" / "佛山, 顺德"
        var parts = input.Split([' ', '\t', '·', ',', '，', '-', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length >= 2 && ContainsCjk(input))
        {
            string target = parts[^1];
            string[] parents = parts[..^1].Select(StripChineseAdminSuffix).Where(s => s.Length > 0).ToArray();
            fallbackParentCity = parents.Length > 0 ? parents[^1] : null;
            AddDistrictOrCityPlans(plans, target, parents);
            return plans;
        }

        // 2. Concatenated Chinese administrative path: e.g. "广东省佛山市顺德区", "佛山市顺德区", "佛山顺德区"
        if (ContainsCjk(input))
        {
            var parents = new List<string>();
            string rest = input;

            // Optional leading province / autonomous region
            int provIdx = rest.IndexOf('省');
            if (provIdx > 0 && provIdx < rest.Length - 1)
            {
                parents.Add(rest[..provIdx]);
                rest = rest[(provIdx + 1)..];
            }
            else
            {
                int zqIdx = rest.IndexOf("自治区", StringComparison.Ordinal);
                if (zqIdx > 0 && zqIdx + 3 < rest.Length)
                {
                    parents.Add(rest[..zqIdx]);
                    rest = rest[(zqIdx + 3)..];
                }
            }

            // Explicit middle "市": e.g. "佛山市顺德区"
            int cityIdx = rest.IndexOf('市');
            if (cityIdx > 0 && cityIdx < rest.Length - 1)
            {
                string cityPart = rest[..cityIdx];
                parents.Add(cityPart);
                fallbackParentCity = cityPart;
                rest = rest[(cityIdx + 1)..];
                AddDistrictOrCityPlans(plans, rest, parents.ToArray());
                return plans;
            }

            // Concatenated city + district without "市": e.g. "佛山顺德区", "深圳南山区", "北京石景山区", "石家庄长安区"
            char lastChar = rest[^1];
            if (lastChar is '区' or '县' or '旗')
            {
                string bare = rest[..^1];
                if (bare.Length >= 4)
                {
                    // Try 2-char city prefix (e.g. 佛山+顺德, 深圳+南山, 北京+石景山)
                    string p2 = bare[..2];
                    string d2 = bare[2..];
                    fallbackParentCity = p2;
                    AddDistrictOrCityPlans(plans, d2 + lastChar, [.. parents, p2]);

                    // For 5+ char base, also try 3-char city prefix (e.g. 石家庄+长安, 哈尔滨+道里)
                    if (bare.Length >= 5)
                    {
                        string p3 = bare[..3];
                        string d3 = bare[3..];
                        if (d3.Length >= 2)
                        {
                            AddDistrictOrCityPlans(plans, d3 + lastChar, [.. parents, p3]);
                        }
                    }

                    // Also try querying the whole bare string directly in case it's a long district name
                    AddDistrictOrCityPlans(plans, rest, parents.ToArray());
                    return plans;
                }

                // Standalone district like "顺德区" / "海淀区"
                AddDistrictOrCityPlans(plans, rest, parents.ToArray());
                return plans;
            }

            // Plain city name like "佛山" or "佛山市"
            if (parents.Count > 0)
            {
                AddDistrictOrCityPlans(plans, rest, parents.ToArray());
                return plans;
            }

            plans.Add(new GeoQueryPlan(rest, [], null, false));
            if (!HasChineseAdminSuffix(rest))
            {
                plans.Add(new GeoQueryPlan(rest + "市", [], null, false));
            }
            return plans;
        }

        // 3. Non-CJK (English / Pinyin)
        plans.Add(new GeoQueryPlan(input, [], null, false));
        return plans;
    }

    private static void AddDistrictOrCityPlans(List<GeoQueryPlan> plans, string target, string[] parents)
    {
        if (string.IsNullOrWhiteSpace(target)) return;
        char last = target[^1];
        if (last is '区' or '县' or '旗' && target.Length >= 3)
        {
            string bare = target[..^1];
            plans.Add(new GeoQueryPlan(bare, parents, last, true));
            plans.Add(new GeoQueryPlan(target, parents, last, true));
        }
        else
        {
            plans.Add(new GeoQueryPlan(target, parents, null, parents.Length > 0));
            if (ContainsCjk(target) && !HasChineseAdminSuffix(target))
            {
                plans.Add(new GeoQueryPlan(target + "市", parents, null, false));
            }
        }
    }

    private static bool MatchesAllParentHints(GeoCandidate candidate, string[] parentHints)
    {
        string combined = $"{candidate.Admin1}|{candidate.Admin2}|{candidate.Admin3}";
        foreach (var rawHint in parentHints)
        {
            string hint = StripChineseAdminSuffix(rawHint);
            if (string.IsNullOrEmpty(hint)) continue;
            if (!combined.Contains(hint, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }
        return true;
    }

    private static string FormatResolvedPlaceName(GeoCandidate candidate, GeoQueryPlan plan)
    {
        string placeName = candidate.Name;
        if (plan.DistrictSuffix.HasValue && !placeName.EndsWith(plan.DistrictSuffix.Value))
        {
            placeName += plan.DistrictSuffix.Value;
        }

        if (plan.IsDistrictQuery && !string.IsNullOrWhiteSpace(candidate.Admin2))
        {
            string cityPrefix = StripChineseAdminSuffix(candidate.Admin2);
            if (!string.IsNullOrEmpty(cityPrefix) &&
                !placeName.StartsWith(cityPrefix, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(StripChineseAdminSuffix(placeName), cityPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return cityPrefix + placeName;
            }
        }

        return placeName;
    }

    private static string StripChineseAdminSuffix(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        string s = text.Trim();
        if (s.EndsWith("自治区", StringComparison.Ordinal)) return s[..^3];
        if (s.EndsWith("特别行政区", StringComparison.Ordinal)) return s[..^5];
        if (s.Length >= 3 && s[^1] is '省' or '市' or '区' or '县' or '旗') return s[..^1];
        return s;
    }

    private static bool IsPopulatedOrAdminFeature(string featureCode)
    {
        return featureCode.StartsWith("PPL", StringComparison.OrdinalIgnoreCase) ||
               featureCode.StartsWith("ADM", StringComparison.OrdinalIgnoreCase);
    }

    private static int GetDistrictFeatureRank(string featureCode, long population)
    {
        return featureCode switch
        {
            "PPLA3" or "ADM3" => 6,
            "PPLX" => 5,
            "PPLA2" => 4,
            "PPLA4" => 3,
            "PPL" => population >= 50_000 ? 4 : 2,
            _ => 0
        };
    }

    private static async Task<List<GeoCandidate>> QueryGeocodingCandidatesAsync(string query, CancellationToken ct)
    {
        var list = new List<GeoCandidate>();
        try
        {
            string url = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(query)}&count=20&language=zh";
            using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return list;

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("results", out var arr) ||
                arr.ValueKind != JsonValueKind.Array)
            {
                return list;
            }

            foreach (var item in arr.EnumerateArray())
            {
                if (!item.TryGetProperty("latitude", out var latEl) ||
                    !item.TryGetProperty("longitude", out var lonEl))
                {
                    continue;
                }

                long id = item.TryGetProperty("id", out var idEl) && idEl.TryGetInt64(out var parsedId) ? parsedId : 0;
                string name = item.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? query) : query;
                string admin1 = item.TryGetProperty("admin1", out var a1El) ? (a1El.GetString() ?? string.Empty) : string.Empty;
                string admin2 = item.TryGetProperty("admin2", out var a2El) ? (a2El.GetString() ?? string.Empty) : string.Empty;
                string admin3 = item.TryGetProperty("admin3", out var a3El) ? (a3El.GetString() ?? string.Empty) : string.Empty;
                long pop = item.TryGetProperty("population", out var pEl) && pEl.TryGetInt64(out var parsedPop) ? parsedPop : 0;
                string feature = item.TryGetProperty("feature_code", out var fEl) ? (fEl.GetString() ?? string.Empty) : string.Empty;

                list.Add(new GeoCandidate(id, name, admin1, admin2, admin3, latEl.GetDouble(), lonEl.GetDouble(), pop, feature));
            }
        }
        catch { }

        return list;
    }

    private static bool ContainsCjk(string text)
    {
        foreach (char ch in text)
        {
            if (ch >= '\u4E00' && ch <= '\u9FFF') return true;
        }
        return false;
    }

    private static bool HasChineseAdminSuffix(string text)
    {
        if (text.Length == 0) return false;
        char last = text[^1];
        return last is '市' or '区' or '县' or '镇' or '乡' or '省' or '州' or '旗' or '盟' or '村';
    }

    private static int GetGeoFeatureRank(string featureCode, long population)
    {
        return featureCode switch
        {
            "PPLC" => 6,
            "PPLA" => 5,
            "PPLA2" => 4,
            "PPLA3" => 3,
            "PPL" => population >= 50_000 ? 3 : 1,
            "PPLA4" => 1,
            _ => 0
        };
    }

    public async Task<WeatherSnapshot?> FetchWeatherAsync(double lat, double lon, string cityName, CancellationToken ct)
    {
        try
        {
            string latStr = lat.ToString("0.####", CultureInfo.InvariantCulture);
            string lonStr = lon.ToString("0.####", CultureInfo.InvariantCulture);
            string url = $"https://api.open-meteo.com/v1/forecast?latitude={latStr}&longitude={lonStr}" +
                         "&current=temperature_2m,apparent_temperature,weather_code,is_day" +
                         "&daily=temperature_2m_max,temperature_2m_min&timezone=auto&forecast_days=1";

            using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);

            var current = doc.RootElement.GetProperty("current");
            if (!current.TryGetProperty("temperature_2m", out var tempEl) || !tempEl.TryGetDouble(out double temp))
            {
                return null;
            }
            double apparent = current.TryGetProperty("apparent_temperature", out var ap) && ap.TryGetDouble(out double apVal) ? apVal : temp;
            int wmoCode = current.TryGetProperty("weather_code", out var wc) && wc.TryGetInt32(out int wcVal) ? wcVal : 0;
            bool isDay = current.TryGetProperty("is_day", out var idEl) && idEl.TryGetInt32(out int idVal)
                ? idVal != 0
                : DateTime.Now.Hour is >= 6 and < 19;

            double maxC = temp;
            double minC = temp;
            if (doc.RootElement.TryGetProperty("daily", out var daily))
            {
                if (daily.TryGetProperty("temperature_2m_max", out var maxArr) && maxArr.ValueKind == JsonValueKind.Array && maxArr.GetArrayLength() > 0 && maxArr[0].TryGetDouble(out double maxVal))
                {
                    maxC = maxVal;
                }
                if (daily.TryGetProperty("temperature_2m_min", out var minArr) && minArr.ValueKind == JsonValueKind.Array && minArr.GetArrayLength() > 0 && minArr[0].TryGetDouble(out double minVal))
                {
                    minC = minVal;
                }
            }

            var (condition, icon, scene) = MapWmoWeatherCode(wmoCode, isDay);
            return new WeatherSnapshot(temp, apparent, maxC, minC, condition, icon, cityName, isDay, scene);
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

    private static async Task<PublicNetworkInfo?> TryFetchIpApiAsync(CancellationToken ct)
    {
        try
        {
            using var resp = await Http.GetAsync(
                "http://ip-api.com/json/?lang=zh-CN&fields=status,query,country,regionName,city,lat,lon,isp",
                ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("status", out var s) && s.GetString() != "success") return null;

            string ip = root.TryGetProperty("query", out var q) ? (q.GetString() ?? "--") : "--";
            string city = root.TryGetProperty("city", out var c) ? (c.GetString() ?? "") : "";
            string region = root.TryGetProperty("regionName", out var r) ? (r.GetString() ?? "") : "";
            string isp = root.TryGetProperty("isp", out var i) ? (i.GetString() ?? "") : "";
            double? lat = root.TryGetProperty("lat", out var la) && la.TryGetDouble(out double laVal) ? laVal : null;
            double? lon = root.TryGetProperty("lon", out var lo) && lo.TryGetDouble(out double loVal) ? loVal : null;

            string locPlace = !string.IsNullOrWhiteSpace(city) ? city : region;
            string loc = string.IsNullOrWhiteSpace(isp) ? locPlace : $"{locPlace} · {ShortenIsp(isp)}";
            return new PublicNetworkInfo(ip, string.IsNullOrWhiteSpace(loc) ? "未知地区" : loc, lat, lon, locPlace);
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

    private static async Task<PublicNetworkInfo?> TryFetchIpSbAsync(CancellationToken ct)
    {
        try
        {
            using var resp = await Http.GetAsync("https://api.ip.sb/geoip", ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string ip = root.TryGetProperty("ip", out var q) ? (q.GetString() ?? "--") : "--";
            string city = root.TryGetProperty("city", out var c) ? (c.GetString() ?? "") : "";
            string country = root.TryGetProperty("country", out var co) ? (co.GetString() ?? "") : "";
            string isp = root.TryGetProperty("organization", out var org) ? (org.GetString() ?? "") : "";
            double? lat = root.TryGetProperty("latitude", out var la) && la.TryGetDouble(out double laVal) ? laVal : null;
            double? lon = root.TryGetProperty("longitude", out var lo) && lo.TryGetDouble(out double loVal) ? loVal : null;

            string locPlace = !string.IsNullOrWhiteSpace(city) ? city : country;
            string loc = string.IsNullOrWhiteSpace(isp) ? locPlace : $"{locPlace} · {ShortenIsp(isp)}";
            return new PublicNetworkInfo(ip, string.IsNullOrWhiteSpace(loc) ? "未知地区" : loc, lat, lon, locPlace);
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

    private static async Task<PublicNetworkInfo?> TryFetchIpWhoIsAsync(CancellationToken ct)
    {
        try
        {
            using var resp = await Http.GetAsync("https://ipwho.is/", ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.False) return null;

            string ip = root.TryGetProperty("ip", out var q) ? (q.GetString() ?? "--") : "--";
            string city = root.TryGetProperty("city", out var c) ? (c.GetString() ?? "") : "";
            string country = root.TryGetProperty("country", out var co) ? (co.GetString() ?? "") : "";
            double? lat = root.TryGetProperty("latitude", out var la) && la.TryGetDouble(out double laVal) ? laVal : null;
            double? lon = root.TryGetProperty("longitude", out var lo) && lo.TryGetDouble(out double loVal) ? loVal : null;

            string locPlace = !string.IsNullOrWhiteSpace(city) ? city : country;
            return new PublicNetworkInfo(ip, string.IsNullOrWhiteSpace(locPlace) ? "未知地区" : locPlace, lat, lon, locPlace);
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

    private static async Task<string?> TryReadWifiSsidAsync(CancellationToken ct)
    {
        Process? proc = null;
        try
        {
            var psi = new ProcessStartInfo("netsh", "wlan show interfaces")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            proc = Process.Start(psi);
            if (proc == null) return null;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(2));

            string output = await proc.StandardOutput.ReadToEndAsync(timeoutCts.Token).ConfigureAwait(false);
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);

            foreach (var rawLine in output.Split('\n'))
            {
                string line = rawLine.Trim();
                // Match "SSID : xxx" while excluding "BSSID"
                if (line.StartsWith("SSID", StringComparison.OrdinalIgnoreCase) &&
                    !line.StartsWith("BSSID", StringComparison.OrdinalIgnoreCase))
                {
                    int colon = line.IndexOf(':');
                    if (colon > 0 && colon + 1 < line.Length)
                    {
                        return line[(colon + 1)..].Trim();
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (proc != null && !proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                }
            }
            catch { }

            if (ct.IsCancellationRequested)
            {
                throw;
            }
        }
        catch { }
        finally
        {
            proc?.Dispose();
        }

        return null;
    }

    private static bool ReadSystemProxyEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Internet Settings",
                writable: false);
            var val = key?.GetValue("ProxyEnable");
            return val is int intVal && intVal == 1;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsVirtualAdapter(NetworkInterface nic)
    {
        string text = (nic.Name + " " + nic.Description).ToLowerInvariant();
        return text.Contains("vethernet", StringComparison.Ordinal) ||
               text.Contains("hyper-v", StringComparison.Ordinal) ||
               text.Contains("vmware", StringComparison.Ordinal) ||
               text.Contains("virtualbox", StringComparison.Ordinal) ||
               text.Contains("wsl", StringComparison.Ordinal) ||
               text.Contains("wintun", StringComparison.Ordinal) ||
               text.Contains("wireguard", StringComparison.Ordinal) ||
               text.Contains("tailscale", StringComparison.Ordinal) ||
               text.Contains("zerotier", StringComparison.Ordinal) ||
               text.Contains("clash", StringComparison.Ordinal) ||
               text.Contains("sing-box", StringComparison.Ordinal) ||
               text.Contains("npcap", StringComparison.Ordinal) ||
               text.Contains("bluetooth", StringComparison.Ordinal) ||
               text.Contains("loopback", StringComparison.Ordinal);
    }

    private static string ShortenIsp(string isp)
    {
        if (isp.Contains("Telecom", StringComparison.OrdinalIgnoreCase) || isp.Contains("电信")) return "电信";
        if (isp.Contains("Unicom", StringComparison.OrdinalIgnoreCase) || isp.Contains("联通")) return "联通";
        if (isp.Contains("Mobile", StringComparison.OrdinalIgnoreCase) || isp.Contains("移动")) return "移动";
        return isp.Length > 10 ? isp[..10] : isp;
    }

    private static (string Condition, string IconSymbol, WeatherSceneType Scene) MapWmoWeatherCode(int code, bool isDay)
    {
        return code switch
        {
            0 => ("晴", "WeatherSunny20", isDay ? WeatherSceneType.SunnyDay : WeatherSceneType.ClearNight),
            1 => ("大部晴朗", "WeatherPartlyCloudyDay20", isDay ? WeatherSceneType.SunnyDay : WeatherSceneType.ClearNight),
            2 => ("多云", "WeatherPartlyCloudyDay20", WeatherSceneType.Cloudy),
            3 => ("阴", "WeatherCloudy20", WeatherSceneType.Overcast),
            45 or 48 => ("雾", "WeatherFog20", WeatherSceneType.Fog),
            51 or 53 or 55 or 56 or 57 => ("毛毛雨", "WeatherRain20", WeatherSceneType.Drizzle),
            61 or 63 or 65 or 66 or 67 or 80 or 81 or 82 => ("雨", "WeatherRain20", WeatherSceneType.Rain),
            71 or 73 or 75 or 77 or 85 or 86 => ("雪", "WeatherSnow20", WeatherSceneType.Snow),
            95 or 96 or 99 => ("雷阵雨", "WeatherThunderstorm20", WeatherSceneType.Thunderstorm),
            _ => ("多云", "WeatherPartlyCloudyDay20", WeatherSceneType.Cloudy)
        };
    }
}
