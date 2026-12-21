using System.Text.Json.Serialization;

namespace MicaDesk.Models;

public enum ServerAuthType
{
    PrivateKey = 0,
    Password = 1
}

public sealed class ServerProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Alias { get; set; } = "my-linux";

    public string Host { get; set; } = string.Empty;

    public int Port { get; set; } = 22;

    public string Username { get; set; } = "root";

    public ServerAuthType AuthType { get; set; } = ServerAuthType.PrivateKey;

    public string PrivateKeyPath { get; set; } = string.Empty;

    /// <summary>
    /// DPAPI-encrypted Base64 string for password authentication. Never stored in plaintext.
    /// </summary>
    public string EncryptedPassword { get; set; } = string.Empty;

    /// <summary>
    /// DPAPI-encrypted Base64 string for optional SSH private key passphrase. Never stored in plaintext.
    /// </summary>
    public string EncryptedPassphrase { get; set; } = string.Empty;

    /// <summary>
    /// Empty means auto-detect external/data drive first (Windows-like experience).
    /// </summary>
    public string DefaultRemotePath { get; set; } = string.Empty;

    public string DefaultLocalDownloadPath { get; set; } = GetSystemDownloadsPath();

    [JsonIgnore]
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(Username) && Port is > 0 and <= 65535;

    [JsonIgnore]
    public string DisplayName =>
        string.IsNullOrWhiteSpace(Alias) ? Host : Alias;

    public static string GetSystemDownloadsPath()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var downloads = System.IO.Path.Combine(userProfile, "Downloads");
        return System.IO.Directory.Exists(downloads)
            ? downloads
            : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    }
}

/// <summary>
/// Multi-server ready storage wrapper (Stage 4 UI focuses on the active primary profile).
/// </summary>
public sealed class ServerProfileStore
{
    public string ActiveProfileId { get; set; } = string.Empty;

    public List<ServerProfile> Profiles { get; set; } = [];
}
