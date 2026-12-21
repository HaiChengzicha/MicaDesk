using System.IO;
using System.Text.Json;
using MicaDesk.Models;

namespace MicaDesk.Services;

public sealed class ServerProfileStorageService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _filePath;
    private readonly object _syncLock = new();

    public ServerProfileStorageService()
    {
        Directory.CreateDirectory(AppSettings.AppDataDirectory);
        _filePath = Path.Combine(AppSettings.AppDataDirectory, "server.json");
    }

    public ServerProfileStore LoadStore()
    {
        lock (_syncLock)
        {
            try
            {
                if (File.Exists(_filePath))
                {
                    var json = File.ReadAllText(_filePath);
                    var store = JsonSerializer.Deserialize<ServerProfileStore>(json, JsonOptions);
                    if (store != null)
                    {
                        return store;
                    }
                }
            }
            catch
            {
                // Fall back to empty store
            }

            return new ServerProfileStore();
        }
    }

    public ServerProfile LoadPrimary()
    {
        var store = LoadStore();
        var active = store.Profiles.FirstOrDefault(p => p.Id == store.ActiveProfileId)
            ?? store.Profiles.FirstOrDefault();

        return active ?? new ServerProfile();
    }

    public void SavePrimary(ServerProfile profile)
    {
        lock (_syncLock)
        {
            ServerProfileStore? store = null;
            if (File.Exists(_filePath))
            {
                try
                {
                    var existingJson = File.ReadAllText(_filePath);
                    store = JsonSerializer.Deserialize<ServerProfileStore>(existingJson, JsonOptions);
                }
                catch
                {
                    // Back up corrupted/unreadable file before overwriting so user data is not silently lost
                    try
                    {
                        var backup = _filePath + ".bak";
                        File.Copy(_filePath, backup, overwrite: true);
                    }
                    catch { }
                    store = new ServerProfileStore();
                }
            }

            store ??= new ServerProfileStore();
            var idx = store.Profiles.FindIndex(p => p.Id == profile.Id);
            if (idx < 0 && !string.IsNullOrEmpty(store.ActiveProfileId))
            {
                idx = store.Profiles.FindIndex(p => p.Id == store.ActiveProfileId);
            }

            if (idx >= 0)
            {
                store.Profiles[idx] = profile;
            }
            else
            {
                store.Profiles.Add(profile);
            }

            store.ActiveProfileId = profile.Id;

            try
            {
                Directory.CreateDirectory(AppSettings.AppDataDirectory);
                var tmp = _filePath + ".tmp";
                var json = JsonSerializer.Serialize(store, JsonOptions);
                File.WriteAllText(tmp, json);
                File.Move(tmp, _filePath, overwrite: true);
            }
            catch
            {
                // Ignore transient IO failures
            }
        }
    }
}
