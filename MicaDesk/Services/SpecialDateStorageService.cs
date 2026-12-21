using System.IO;
using System.Text.Json;
using MicaDesk.Models;

namespace MicaDesk.Services;

public sealed class SpecialDateStorageService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _filePath;
    private readonly object _syncLock = new();

    public event Action? SpecialDatesChanged;

    public SpecialDateStorageService()
    {
        Directory.CreateDirectory(AppSettings.AppDataDirectory);
        _filePath = Path.Combine(AppSettings.AppDataDirectory, "special_dates.json");
    }

    public List<SpecialDateItem> LoadAll()
    {
        lock (_syncLock)
        {
            try
            {
                if (!File.Exists(_filePath))
                {
                    return [];
                }

                var json = File.ReadAllText(_filePath);
                return JsonSerializer.Deserialize<List<SpecialDateItem>>(json, JsonOptions) ?? [];
            }
            catch
            {
                return [];
            }
        }
    }

    public void SaveAll(IEnumerable<SpecialDateItem> items)
    {
        bool saved = false;
        lock (_syncLock)
        {
            try
            {
                Directory.CreateDirectory(AppSettings.AppDataDirectory);
                var tmp = _filePath + ".tmp";
                var json = JsonSerializer.Serialize(items.ToList(), JsonOptions);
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
            SpecialDatesChanged?.Invoke();
        }
    }
}
