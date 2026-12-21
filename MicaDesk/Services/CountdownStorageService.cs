using System.IO;
using System.Text.Json;
using MicaDesk.Models;

namespace MicaDesk.Services;

public sealed class CountdownStorageService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _filePath;
    private readonly object _syncLock = new();

    public event Action? CountdownsChanged;

    public CountdownStorageService()
    {
        Directory.CreateDirectory(AppSettings.AppDataDirectory);
        _filePath = Path.Combine(AppSettings.AppDataDirectory, "countdowns.json");
    }

    public bool TryLoadAll(out List<CountdownItem> items)
    {
        lock (_syncLock)
        {
            try
            {
                if (!File.Exists(_filePath))
                {
                    items = [];
                    return true;
                }

                var json = File.ReadAllText(_filePath);
                items = JsonSerializer.Deserialize<List<CountdownItem>>(json, JsonOptions) ?? [];
                return true;
            }
            catch
            {
                items = [];
                return false;
            }
        }
    }

    public List<CountdownItem> LoadAll()
    {
        TryLoadAll(out var items);
        return items;
    }

    public void SaveAll(IEnumerable<CountdownItem> items)
    {
        lock (_syncLock)
        {
            try
            {
                Directory.CreateDirectory(AppSettings.AppDataDirectory);
                var tmp = _filePath + ".tmp";
                var json = JsonSerializer.Serialize(items.ToList(), JsonOptions);
                File.WriteAllText(tmp, json);
                File.Move(tmp, _filePath, overwrite: true);
            }
            catch
            {
                // Ignore transient IO failures
            }
        }
        CountdownsChanged?.Invoke();
    }
}
