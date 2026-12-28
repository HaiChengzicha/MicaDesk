using System.IO;
using System.Text.Json;
using MicaDesk.Models;

namespace MicaDesk.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _settingsPath;
    private readonly object _syncLock = new();

    private volatile AppSettings _current = null!;

    public AppSettings Current
    {
        get => _current;
        private set => _current = value;
    }

    public event Action? SettingsChanged;

    public SettingsService()
    {
        Directory.CreateDirectory(AppSettings.AppDataDirectory);
        _settingsPath = Path.Combine(AppSettings.AppDataDirectory, "settings.json");
        Current = Load();
    }

    private AppSettings Load()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                var json = File.ReadAllText(_settingsPath);
                var parsed = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (parsed != null)
                {
                    parsed.Normalize();
                    return parsed;
                }
            }
        }
        catch
        {
            // Fall back to defaults on corrupted config
        }

        var defaults = new AppSettings();
        defaults.Normalize();
        return defaults;
    }

    public void EnsureMigrated(bool hasExistingServerConfig)
    {
        if (Current.SettingsSchemaVersion >= 3)
        {
            return;
        }

        // Preserve v2 user setup: enable server tab only if server.json is already configured
        Current.EnableServerTab = hasExistingServerConfig;
        Current.SettingsSchemaVersion = 3;
        Current.Normalize();
        Save();
    }

    public void ReloadFromDisk()
    {
        lock (_syncLock)
        {
            Current = Load();
        }
        SettingsChanged?.Invoke();
    }

    public void Save()
    {
        Current.Normalize();
        lock (_syncLock)
        {
            try
            {
                Directory.CreateDirectory(AppSettings.AppDataDirectory);
                var tmp = _settingsPath + ".tmp";
                var json = JsonSerializer.Serialize(Current, JsonOptions);
                File.WriteAllText(tmp, json);
                File.Move(tmp, _settingsPath, overwrite: true);
            }
            catch
            {
                // Ignore transient IO failures during exit/settings updates
            }
        }
        SettingsChanged?.Invoke();
    }
}
