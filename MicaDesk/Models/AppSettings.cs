using System.Text.Json.Serialization;

namespace MicaDesk.Models;

public sealed class AppSettings
{
    public const string SectionWeather = "weather";
    public const string SectionCourses = "courses";
    public const string SectionTasks = "tasks";
    public const string SectionNetworkHoliday = "network_holiday";
    public const string SectionCountUps = "countups";

    public static readonly string[] AllOverviewSectionKeys =
    [
        SectionWeather,
        SectionCourses,
        SectionTasks,
        SectionNetworkHoliday,
        SectionCountUps
    ];

    public static readonly string[] ValidGlassThemes = ["Dark", "Light"];
    public static readonly string[] ValidGlassOpacityPresets = ["Crystal", "Balanced", "Deep"];

    public int SettingsSchemaVersion { get; set; }

    public bool IsPinned { get; set; }

    public int LastActiveTabIndex { get; set; }

    public string ToggleHotkey { get; set; } = "Alt+Q";

    public bool IsServerMonitorCollapsed { get; set; }

    // Desktop floating widget settings
    public bool ShowDesktopWidget { get; set; } = true;

    public bool WidgetTopmost { get; set; }

    public bool WidgetLocked { get; set; }

    public double? WidgetLeft { get; set; }

    public double? WidgetTop { get; set; }

    // Tab-level module toggles (0=Overview, 1=Schedule, 2=Courses, 3=Countdown, 4=Server)
    public bool EnableOverviewTab { get; set; } = true;

    public bool EnableScheduleTab { get; set; } = true;

    public bool EnableCoursesTab { get; set; } = true;

    public bool EnableCountdownTab { get; set; } = true;

    public bool EnableServerTab { get; set; } = false;

    // Overview widget toggles
    public bool WidgetShowWeather { get; set; } = true;

    public bool WidgetShowCourses { get; set; } = true;

    public bool WidgetShowNetwork { get; set; } = true;

    public bool WidgetShowHolidays { get; set; } = true;

    public bool WidgetShowTodayTasks { get; set; } = true;

    public bool WidgetShowCountUps { get; set; } = true;

    public List<string> OverviewSectionOrder { get; set; } = [.. AllOverviewSectionKeys];

    // Frosted glass & appearance settings
    public string GlassTheme { get; set; } = "Dark";

    public string GlassOpacityPreset { get; set; } = "Balanced";

    public double GlassCornerRadius { get; set; } = 8.0;

    public double CardWidth { get; set; } = 368.0;

    public string AccentColorHex { get; set; } = "#52C5FF";

    public bool EnableAnimations { get; set; } = true;

    public bool EnableLiveWeatherBackdrop { get; set; } = true;

    public string WeatherBackdropOverride { get; set; } = string.Empty;

    public string WeatherCity { get; set; } = string.Empty;

    public double? CachedWeatherLat { get; set; }

    public double? CachedWeatherLon { get; set; }

    public string CachedWeatherCityName { get; set; } = string.Empty;

    public List<string> PinnedCountUpIds { get; set; } = [];

    public string PinnedCountdownId { get; set; } = string.Empty;

    public void Normalize()
    {
        // Ensure at least one desktop tab stays enabled
        if (!EnableOverviewTab && !EnableScheduleTab && !EnableCoursesTab && !EnableCountdownTab && !EnableServerTab)
        {
            EnableOverviewTab = true;
        }

        // Normalize OverviewSectionOrder to contain all 5 valid unique keys
        var validSet = new HashSet<string>(AllOverviewSectionKeys, StringComparer.Ordinal);
        var normalized = new List<string>(AllOverviewSectionKeys.Length);
        if (OverviewSectionOrder != null)
        {
            foreach (var key in OverviewSectionOrder)
            {
                if (!string.IsNullOrWhiteSpace(key) && validSet.Contains(key) && !normalized.Contains(key))
                {
                    normalized.Add(key);
                }
            }
        }
        foreach (var key in AllOverviewSectionKeys)
        {
            if (!normalized.Contains(key))
            {
                normalized.Add(key);
            }
        }
        OverviewSectionOrder = normalized;

        if (!ValidGlassThemes.Contains(GlassTheme, StringComparer.OrdinalIgnoreCase))
        {
            GlassTheme = "Dark";
        }
        else
        {
            GlassTheme = string.Equals(GlassTheme, "Light", StringComparison.OrdinalIgnoreCase) ? "Light" : "Dark";
        }

        if (!ValidGlassOpacityPresets.Contains(GlassOpacityPreset, StringComparer.OrdinalIgnoreCase))
        {
            GlassOpacityPreset = "Balanced";
        }
        else
        {
            GlassOpacityPreset = GlassOpacityPreset.Equals("Crystal", StringComparison.OrdinalIgnoreCase)
                ? "Crystal"
                : GlassOpacityPreset.Equals("Deep", StringComparison.OrdinalIgnoreCase)
                    ? "Deep"
                    : "Balanced";
        }

        GlassCornerRadius = 8.0;
        CardWidth = Math.Clamp(CardWidth, 340.0, 420.0);

        if (string.IsNullOrWhiteSpace(AccentColorHex) || !AccentColorHex.StartsWith('#'))
        {
            AccentColorHex = "#52C5FF";
        }

        PinnedCountUpIds ??= [];
        PinnedCountdownId ??= string.Empty;
        WeatherCity ??= string.Empty;
        WeatherBackdropOverride ??= string.Empty;
        CachedWeatherCityName ??= string.Empty;
        ToggleHotkey = string.IsNullOrWhiteSpace(ToggleHotkey) ? "Alt+Q" : ToggleHotkey;
    }

    [JsonIgnore]
    public static string AppDataDirectory =>
        System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "MicaDesk");
}
