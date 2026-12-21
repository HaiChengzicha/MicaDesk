using System.IO;
using System.Text.Json;
using MicaDesk.Models;

namespace MicaDesk.Services;

public sealed class MicaDeskBackupBundle
{
    public int FormatVersion { get; set; } = 3;
    public DateTime ExportedAt { get; set; } = DateTime.Now;
    public AppSettings? Settings { get; set; }
    public List<ScheduleItem>? Schedules { get; set; }
    public CourseScheduleData? Courses { get; set; }
    public List<CountdownItem>? Countdowns { get; set; }
    public List<SpecialDateItem>? SpecialDates { get; set; }
}

public sealed class BackupService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly SettingsService _settingsService;
    private readonly ScheduleStorageService _scheduleStorage;
    private readonly CourseScheduleStorageService _courseStorage;
    private readonly CountdownStorageService _countdownStorage;
    private readonly SpecialDateStorageService _specialDateStorage;

    public event Action? BackupImported;

    public BackupService(
        SettingsService settingsService,
        ScheduleStorageService scheduleStorage,
        CourseScheduleStorageService courseStorage,
        CountdownStorageService countdownStorage,
        SpecialDateStorageService specialDateStorage)
    {
        _settingsService = settingsService;
        _scheduleStorage = scheduleStorage;
        _courseStorage = courseStorage;
        _countdownStorage = countdownStorage;
        _specialDateStorage = specialDateStorage;
    }

    public void ExportToFile(string filePath)
    {
        var bundle = new MicaDeskBackupBundle
        {
            FormatVersion = 3,
            ExportedAt = DateTime.Now,
            Settings = _settingsService.Current,
            Schedules = _scheduleStorage.LoadAll(),
            Courses = _courseStorage.Load(),
            Countdowns = _countdownStorage.LoadAll(),
            SpecialDates = _specialDateStorage.LoadAll()
        };

        var json = JsonSerializer.Serialize(bundle, JsonOptions);
        File.WriteAllText(filePath, json);
    }

    public (bool Success, string Message) ImportFromFile(string filePath)
    {
        try
        {
            if (!File.Exists(filePath))
            {
                return (false, "备份文件不存在");
            }

            var json = File.ReadAllText(filePath);
            var bundle = JsonSerializer.Deserialize<MicaDeskBackupBundle>(json, JsonOptions);
            if (bundle == null || bundle.FormatVersion < 1)
            {
                return (false, "无法识别的备份文件格式");
            }

            if (bundle.Schedules != null)
            {
                _scheduleStorage.SaveAll(bundle.Schedules);
            }

            if (bundle.Courses != null)
            {
                bundle.Courses.EnsureDefaults();
                _courseStorage.Save(bundle.Courses);
            }

            if (bundle.Countdowns != null)
            {
                _countdownStorage.SaveAll(bundle.Countdowns);
            }

            if (bundle.SpecialDates != null)
            {
                _specialDateStorage.SaveAll(bundle.SpecialDates);
            }

            if (bundle.Settings != null)
            {
                bundle.Settings.SettingsSchemaVersion = Math.Max(3, bundle.Settings.SettingsSchemaVersion);
                bundle.Settings.Normalize();
                var settingsPath = Path.Combine(AppSettings.AppDataDirectory, "settings.json");
                Directory.CreateDirectory(AppSettings.AppDataDirectory);
                var tmp = settingsPath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(bundle.Settings, JsonOptions));
                File.Move(tmp, settingsPath, overwrite: true);
                _settingsService.ReloadFromDisk();
            }

            BackupImported?.Invoke();
            return (true, $"已成功恢复备份（导出时间：{bundle.ExportedAt:yyyy-MM-dd HH:mm}）");
        }
        catch (Exception ex)
        {
            return (false, $"导入失败：{ex.Message}");
        }
    }
}
