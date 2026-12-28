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
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly CancellationToken _disposeToken;

    private volatile ServerProfile? _activeProfile;
    private SshClient? _sshClient;
    private SftpClient? _sftpClient;
    private int _disposed;

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public bool IsConnected
    {
        get
        {
            if (IsDisposed) return false;
            try
            {
                var ssh = Volatile.Read(ref _sshClient);
                var sftp = Volatile.Read(ref _sftpClient);
                return (ssh?.IsConnected == true) || (sftp?.IsConnected == true);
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
        _disposeToken = _disposeCts.Token;
    }

    public string ActiveProfileKey
    {
        get
        {
            var p = _activeProfile;
            return p == null ? string.Empty : $"{p.Host?.Trim()}|{p.Port}|{p.Username?.Trim()}";
        }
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
                // Only answer password prompts; leave OTP / 2FA prompts untouched
                foreach (var prompt in args.Prompts)
                {
                    string req = prompt.Request ?? string.Empty;
                    if (args.Prompts.Count() == 1 ||
                        req.Contains("password", StringComparison.OrdinalIgnoreCase) ||
                        req.Contains("密码", StringComparison.Ordinal))
                    {
                        prompt.Response = password;
                    }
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
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposeToken);
        var linkedCt = linkedCts.Token;

        await _sshLock.WaitAsync(linkedCt).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    var client = await EnsureSshConnectedLockedAsync(linkedCt).ConfigureAwait(false);
                    var sw = Stopwatch.StartNew();
                    using var cmd = client.CreateCommand(commandText);
                    cmd.CommandTimeout = TimeSpan.FromSeconds(8);
                    string result = await Task.Run(() => cmd.Execute(), linkedCt).ConfigureAwait(false);
                    sw.Stop();
                    return (result, (int)Math.Max(1, sw.ElapsedMilliseconds));
                }
                catch (Exception ex) when (attempt == 0 && IsTransientConnectionError(ex) && !linkedCt.IsCancellationRequested)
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
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposeToken);
        var linkedCt = linkedCts.Token;

        await _sftpLock.WaitAsync(linkedCt).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    var client = await EnsureSftpConnectedLockedAsync(linkedCt).ConfigureAwait(false);
                    return await Task.Run(() => action(client), linkedCt).ConfigureAwait(false);
                }
                catch (Exception ex) when (attempt == 0 && IsTransientConnectionError(ex) && !linkedCt.IsCancellationRequested)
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
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposeToken);
        var profile = _activeProfile ?? throw new InvalidOperationException("尚未配置服务器连接。");
        var connInfo = BuildConnectionInfo(profile);
        var client = new SftpClient(connInfo)
        {
            KeepAliveInterval = KeepAliveInterval,
            OperationTimeout = TimeSpan.FromSeconds(30)
        };
        try
        {
            await client.ConnectAsync(linkedCts.Token).ConfigureAwait(false);
            if (IsDisposed)
            {
                try { client.Dispose(); } catch { }
                throw new ObjectDisposedException(nameof(SshConnectionService));
            }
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
        ObjectDisposedException.ThrowIf(IsDisposed, this);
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
            if (IsDisposed)
            {
                try { client.Dispose(); } catch { }
                throw new ObjectDisposedException(nameof(SshConnectionService));
            }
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
        ObjectDisposedException.ThrowIf(IsDisposed, this);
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
            if (IsDisposed)
            {
                try { client.Dispose(); } catch { }
                throw new ObjectDisposedException(nameof(SshConnectionService));
            }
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
        if (IsDisposed) return false;
        return ex is SshConnectionException
            or SshOperationTimeoutException
            or SocketException
            or IOException;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        // Cancel in-flight waits and connects first so locks drain promptly.
        // Intentionally leave _sshLock, _sftpLock, and _disposeCts undisposed
        // (none hold OS WaitHandles) to avoid ObjectDisposedException races.
        try { _disposeCts.Cancel(); } catch { }

        _sshLock.Wait();
        try
        {
            DisposeSshLocked();
        }
        finally
        {
            _sshLock.Release();
        }

        _sftpLock.Wait();
        try
        {
            DisposeSftpLocked();
        }
        finally
        {
            _sftpLock.Release();
        }
    }
}
