using System.IO;
using System.Text.Json;
using MicaDesk.Models;

namespace MicaDesk.Services;

public sealed class ServerProfileStorageService
{
    public const int MaxProfiles = 2;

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

    public ServerProfileStore UpsertProfile(ServerProfile profile, bool setActive = true)
    {
        lock (_syncLock)
        {
            var store = LoadStoreUnsafe();
            var idx = store.Profiles.FindIndex(p => p.Id == profile.Id);
            if (idx >= 0)
            {
                store.Profiles[idx] = profile;
            }
            else
            {
                if (store.Profiles.Count >= MaxProfiles)
                {
                    store.Profiles[MaxProfiles - 1] = profile;
                }
                else
                {
                    store.Profiles.Add(profile);
                }
            }

            if (setActive || string.IsNullOrEmpty(store.ActiveProfileId))
            {
                store.ActiveProfileId = profile.Id;
            }

            WriteStoreUnsafe(store);
            return store;
        }
    }

    public ServerProfileStore SetActiveProfile(string profileId)
    {
        lock (_syncLock)
        {
            var store = LoadStoreUnsafe();
            if (store.Profiles.Any(p => p.Id == profileId))
            {
                store.ActiveProfileId = profileId;
                WriteStoreUnsafe(store);
            }
            return store;
        }
    }

    public ServerProfileStore DeleteProfile(string profileId)
    {
        lock (_syncLock)
        {
            var store = LoadStoreUnsafe();
            store.Profiles.RemoveAll(p => p.Id == profileId);
            if (string.Equals(store.ActiveProfileId, profileId, StringComparison.Ordinal))
            {
                store.ActiveProfileId = store.Profiles.FirstOrDefault()?.Id ?? string.Empty;
            }
            WriteStoreUnsafe(store);
            return store;
        }
    }

    public void SavePrimary(ServerProfile profile)
    {
        UpsertProfile(profile, setActive: true);
    }

    private ServerProfileStore LoadStoreUnsafe()
    {
        if (File.Exists(_filePath))
        {
            try
            {
                var existingJson = File.ReadAllText(_filePath);
                var parsed = JsonSerializer.Deserialize<ServerProfileStore>(existingJson, JsonOptions);
                if (parsed != null)
                {
                    parsed.Profiles ??= [];
                    if (parsed.Profiles.Count > MaxProfiles)
                    {
                        parsed.Profiles = parsed.Profiles.Take(MaxProfiles).ToList();
                    }
                    return parsed;
                }
            }
            catch
            {
                try
                {
                    var backup = _filePath + ".bak";
                    File.Copy(_filePath, backup, overwrite: true);
                }
                catch { }
            }
        }
        return new ServerProfileStore();
    }

    private void WriteStoreUnsafe(ServerProfileStore store)
    {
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
