using System.IO;
using System.Text.Json;
using MicaDesk.Models;

namespace MicaDesk.Services;

public sealed class CourseScheduleStorageService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _filePath;
    private readonly object _syncLock = new();

    public event Action? CoursesChanged;

    public CourseScheduleStorageService()
    {
        Directory.CreateDirectory(AppSettings.AppDataDirectory);
        _filePath = Path.Combine(AppSettings.AppDataDirectory, "courses.json");
    }

    public CourseScheduleData Load()
    {
        lock (_syncLock)
        {
            try
            {
                if (File.Exists(_filePath))
                {
                    var json = File.ReadAllText(_filePath);
                    var parsed = JsonSerializer.Deserialize<CourseScheduleData>(json, JsonOptions);
                    if (parsed != null)
                    {
                        parsed.EnsureDefaults();
                        return parsed;
                    }
                }
            }
            catch
            {
                // Fall back to default empty schedule
            }
        }

        var fresh = new CourseScheduleData();
        fresh.EnsureDefaults();
        return fresh;
    }

    public void Save(CourseScheduleData data)
    {
        data.EnsureDefaults();
        bool saved = false;
        lock (_syncLock)
        {
            try
            {
                Directory.CreateDirectory(AppSettings.AppDataDirectory);
                var tmp = _filePath + ".tmp";
                var json = JsonSerializer.Serialize(data, JsonOptions);
                File.WriteAllText(tmp, json);
                File.Move(tmp, _filePath, overwrite: true);
                saved = true;
            }
            catch
            {
                // Ignore transient IO failures
            }
        }

        if (saved)
        {
            CoursesChanged?.Invoke();
        }
    }
}
