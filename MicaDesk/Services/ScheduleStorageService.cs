using System.IO;
using System.Text.Json;
using MicaDesk.Models;

namespace MicaDesk.Services;

public sealed class ScheduleStorageService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _schedulesPath;
    private readonly object _syncLock = new();

    public ScheduleStorageService()
    {
        Directory.CreateDirectory(AppSettings.AppDataDirectory);
        _schedulesPath = Path.Combine(AppSettings.AppDataDirectory, "schedules.json");
    }

    public List<ScheduleItem> LoadAll()
    {
        lock (_syncLock)
        {
            try
            {
                if (!File.Exists(_schedulesPath))
                {
                    return [];
                }

                var json = File.ReadAllText(_schedulesPath);
                var items = JsonSerializer.Deserialize<List<ScheduleItem>>(json, JsonOptions);
                return items ?? [];
            }
            catch
            {
                return [];
            }
        }
    }

    public void SaveAll(IEnumerable<ScheduleItem> items)
    {
        lock (_syncLock)
        {
            try
            {
                Directory.CreateDirectory(AppSettings.AppDataDirectory);
                var tempPath = _schedulesPath + ".tmp";
                var json = JsonSerializer.Serialize(items.ToList(), JsonOptions);
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, _schedulesPath, overwrite: true);
            }
            catch
            {
                // Ignore transient IO failures
            }
        }
    }
}
