using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using Renci.SshNet;
using Renci.SshNet.Common;
using MicaDesk.Models;

namespace MicaDesk.Services;

public sealed class SshConnectionService : IDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(20);

    private readonly CredentialVault _vault;
    private readonly SemaphoreSlim _sshLock = new(1, 1);
    private readonly SemaphoreSlim _sftpLock = new(1, 1);

    private volatile ServerProfile? _activeProfile;
    private SshClient? _sshClient;
    private SftpClient? _sftpClient;
    private volatile bool _disposed;

    public bool IsConnected
    {
        get
        {
            if (_disposed) return false;
            try
            {
                return (_sshClient?.IsConnected == true) || (_sftpClient?.IsConnected == true);
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
        }
    }

    public SshConnectionService(CredentialVault vault)
    {
        _vault = vault;
    }

    public void SetActiveProfile(ServerProfile profile)
    {
        _activeProfile = profile;
    }

    public ConnectionInfo BuildConnectionInfo(ServerProfile profile, string? plainPasswordOverride = null, string? plainPassphraseOverride = null)
    {
        if (string.IsNullOrWhiteSpace(profile.Host))
        {
            throw new InvalidOperationException("请先填写服务器地址。");
        }

        if (string.IsNullOrWhiteSpace(profile.Username))
        {
            throw new InvalidOperationException("请先填写 SSH 用户名。");
        }

        if (profile.Port is < 1 or > 65535)
        {
            throw new InvalidOperationException("SSH 端口号必须在 1–65535 之间。");
        }

        var authMethods = new List<AuthenticationMethod>();
        string username = profile.Username.Trim();

        if (profile.AuthType == ServerAuthType.PrivateKey)
        {
            if (string.IsNullOrWhiteSpace(profile.PrivateKeyPath) || !File.Exists(profile.PrivateKeyPath))
            {
                throw new FileNotFoundException("找不到指定的 SSH 私钥文件。", profile.PrivateKeyPath);
            }

            string passphrase = plainPassphraseOverride ?? _vault.Unprotect(profile.EncryptedPassphrase);
            var keyFile = string.IsNullOrEmpty(passphrase)
                ? new PrivateKeyFile(profile.PrivateKeyPath)
                : new PrivateKeyFile(profile.PrivateKeyPath, passphrase);

            authMethods.Add(new PrivateKeyAuthenticationMethod(username, keyFile));
        }
        else
        {
            string password = plainPasswordOverride ?? _vault.Unprotect(profile.EncryptedPassword);
            if (string.IsNullOrEmpty(password))
            {
                throw new InvalidOperationException("请先输入 SSH 登录密码。");
            }

            authMethods.Add(new PasswordAuthenticationMethod(username, password));

            // Also support PAM keyboard-interactive password authentication used by many Linux distros
            var kbAuth = new KeyboardInteractiveAuthenticationMethod(username);
            kbAuth.AuthenticationPrompt += (_, args) =>
            {
                foreach (var prompt in args.Prompts)
                {
                    prompt.Response = password;
                }
            };
            authMethods.Add(kbAuth);
        }

        return new ConnectionInfo(profile.Host.Trim(), profile.Port, username, [.. authMethods])
        {
            Timeout = ConnectTimeout
        };
    }

    public async Task<(int LatencyMs, string HomeDirectory)> TestConnectionAsync(
        ServerProfile profile,
        string? plainPasswordOverride,
        string? plainPassphraseOverride,
        CancellationToken ct)
    {
        var connInfo = BuildConnectionInfo(profile, plainPasswordOverride, plainPassphraseOverride);
        var sw = Stopwatch.StartNew();

        using var client = new SshClient(connInfo)
        {
            KeepAliveInterval = KeepAliveInterval
        };

        await client.ConnectAsync(ct).ConfigureAwait(false);
        sw.Stop();

        string homeDir = "/";
        using (var cmd = client.CreateCommand("pwd"))
        {
            cmd.CommandTimeout = TimeSpan.FromSeconds(5);
            var output = await Task.Run(() => cmd.Execute(), ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(output))
            {
                homeDir = output.Trim();
            }
        }

        client.Disconnect();
        return ((int)Math.Max(1, sw.ElapsedMilliseconds), homeDir);
    }

    public async Task<(string Output, int LatencyMs)> RunCommandWithReconnectAsync(string commandText, CancellationToken ct)
    {
        await _sshLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    var client = await EnsureSshConnectedLockedAsync(ct).ConfigureAwait(false);
                    var sw = Stopwatch.StartNew();
                    using var cmd = client.CreateCommand(commandText);
                    cmd.CommandTimeout = TimeSpan.FromSeconds(8);
                    string result = await Task.Run(() => cmd.Execute(), ct).ConfigureAwait(false);
                    sw.Stop();
                    return (result, (int)Math.Max(1, sw.ElapsedMilliseconds));
                }
                catch (Exception ex) when (attempt == 0 && IsTransientConnectionError(ex) && !ct.IsCancellationRequested)
                {
                    DisposeSshLocked();
                }
            }

            throw new IOException("SSH 连接已断开，重连失败。");
        }
        finally
        {
            _sshLock.Release();
        }
    }

    public async Task<T> ExecuteSftpWithReconnectAsync<T>(Func<SftpClient, T> action, CancellationToken ct)
    {
        await _sftpLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    var client = await EnsureSftpConnectedLockedAsync(ct).ConfigureAwait(false);
                    return await Task.Run(() => action(client), ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (attempt == 0 && IsTransientConnectionError(ex) && !ct.IsCancellationRequested)
                {
                    DisposeSftpLocked();
                }
            }

            throw new IOException("SFTP 连接已断开，重连失败。");
        }
        finally
        {
            _sftpLock.Release();
        }
    }

    /// <summary>
    /// Creates a dedicated on-demand SFTP client for streaming uploads/downloads so transfers never block UI browsing
    /// and can be immediately aborted via CancellationToken.
    /// </summary>
    public async Task<SftpClient> OpenDedicatedTransferClientAsync(CancellationToken ct)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(SshConnectionService));
        var profile = _activeProfile ?? throw new InvalidOperationException("尚未配置服务器连接。");
        var connInfo = BuildConnectionInfo(profile);
        var client = new SftpClient(connInfo)
        {
            KeepAliveInterval = KeepAliveInterval,
            OperationTimeout = TimeSpan.FromSeconds(30)
        };
        try
        {
            await client.ConnectAsync(ct).ConfigureAwait(false);
            return client;
        }
        catch
        {
            try { client.Dispose(); } catch { }
            throw;
        }
    }

    public async Task DisconnectAllAsync()
    {
        await _sshLock.WaitAsync().ConfigureAwait(false);
        try
        {
            DisposeSshLocked();
        }
        finally
        {
            _sshLock.Release();
        }

        await _sftpLock.WaitAsync().ConfigureAwait(false);
        try
        {
            DisposeSftpLocked();
        }
        finally
        {
            _sftpLock.Release();
        }
    }

    private async Task<SshClient> EnsureSshConnectedLockedAsync(CancellationToken ct)
    {
        if (_sshClient is { IsConnected: true })
        {
            return _sshClient;
        }

        DisposeSshLocked();
        var profile = _activeProfile ?? throw new InvalidOperationException("尚未配置服务器连接。");
        var connInfo = BuildConnectionInfo(profile);
        var client = new SshClient(connInfo)
        {
            KeepAliveInterval = KeepAliveInterval
        };
        try
        {
            await client.ConnectAsync(ct).ConfigureAwait(false);
            _sshClient = client;
            return client;
        }
        catch
        {
            try { client.Dispose(); } catch { }
            throw;
        }
    }

    private async Task<SftpClient> EnsureSftpConnectedLockedAsync(CancellationToken ct)
    {
        if (_sftpClient is { IsConnected: true })
        {
            return _sftpClient;
        }

        DisposeSftpLocked();
        var profile = _activeProfile ?? throw new InvalidOperationException("尚未配置服务器连接。");
        var connInfo = BuildConnectionInfo(profile);
        var client = new SftpClient(connInfo)
        {
            KeepAliveInterval = KeepAliveInterval,
            OperationTimeout = TimeSpan.FromSeconds(15)
        };
        try
        {
            await client.ConnectAsync(ct).ConfigureAwait(false);
            _sftpClient = client;
            return client;
        }
        catch
        {
            try { client.Dispose(); } catch { }
            throw;
        }
    }

    private void DisposeSshLocked()
    {
        if (_sshClient != null)
        {
            try
            {
                if (_sshClient.IsConnected) _sshClient.Disconnect();
            }
            catch { }
            try { _sshClient.Dispose(); } catch { }
            _sshClient = null;
        }
    }

    private void DisposeSftpLocked()
    {
        if (_sftpClient != null)
        {
            try
            {
                if (_sftpClient.IsConnected) _sftpClient.Disconnect();
            }
            catch { }
            try { _sftpClient.Dispose(); } catch { }
            _sftpClient = null;
        }
    }

    private bool IsTransientConnectionError(Exception ex)
    {
        if (_disposed) return false;
        return ex is SshConnectionException
            or SshOperationTimeoutException
            or SocketException
            or IOException;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DisposeSshLocked();
        DisposeSftpLocked();
    }
}
