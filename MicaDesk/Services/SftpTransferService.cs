using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;
using MicaDesk.Helpers;
using MicaDesk.Models;

namespace MicaDesk.Services;

public sealed class SftpTransferService
{
    private const int BufferSize = 64 * 1024;
    private static readonly HashSet<string> VirtualFsTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "tmpfs", "devtmpfs", "squashfs", "overlay", "proc", "sysfs", "cgroup", "cgroup2",
        "efivarfs", "autofs", "devpts", "mqueue", "hugetlbfs", "debugfs", "tracefs",
        "rpc_pipefs", "nsfs", "pstore", "securityfs", "fusectl", "configfs", "binfmt_misc",
        "fuse.lxcfs", "fuse.portal", "fuse.gvfsd-fuse"
    };

    private static readonly HashSet<string> HiddenSystemNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "lost+found",
        "System Volume Information",
        "Recycler",
        "Recycled",
        "desktop.ini",
        "Thumbs.db",
        "pagefile.sys",
        "hiberfil.sys",
        "swapfile.sys",
        "bootmgr",
        "BOOTNXT",
        "DumpStack.log.tmp",
        "Config.Msi",
        "Recovery",
        "found.000"
    };

    private readonly SshConnectionService _sshService;

    public string ConnectionKey => _sshService.ActiveProfileKey;

    public SftpTransferService(SshConnectionService sshService)
    {
        _sshService = sshService;
    }

    /// <summary>
    /// Discovers mounted physical/external drives on the Linux host (excluding virtual/boot/docker mounts),
    /// ordering external/data drives first for a Windows "This PC" style file experience.
    /// </summary>
    public async Task<List<RemoteDriveItem>> DiscoverDrivesAsync(CancellationToken ct)
    {
        var (output, _) = await _sshService
            .RunCommandWithReconnectAsync("df -PkT 2>/dev/null | tail -n +2", ct)
            .ConfigureAwait(false);

        var drives = new List<RemoteDriveItem>();
        var seenMountPoints = new HashSet<string>(StringComparer.Ordinal);
        var seenDevices = new Dictionary<string, RemoteDriveItem>(StringComparer.Ordinal);

        foreach (var rawLine in output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            // Columns: Filesystem Type 1024-blocks Used Available Capacity Mounted-on (may contain spaces)
            var parts = rawLine.Split(' ', 7, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 7) continue;

            string device = parts[0].Trim();
            string fsType = parts[1].Trim();
            if (!long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out long totalKb) ||
                !long.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out long usedKb) ||
                !long.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out long availKb))
            {
                continue;
            }

            string mountPoint = NormalizeRemotePath(parts[6].Trim());

            if (totalKb <= 0 || VirtualFsTypes.Contains(fsType))
            {
                continue;
            }

            if (IsIgnoredSystemMount(mountPoint))
            {
                continue;
            }

            bool isRoot = mountPoint == "/";
            bool isBlockOrNetworkDevice =
                device.StartsWith("/dev/", StringComparison.Ordinal) ||
                fsType.Equals("fuseblk", StringComparison.OrdinalIgnoreCase) ||
                fsType.Equals("ntfs", StringComparison.OrdinalIgnoreCase) ||
                fsType.Equals("ntfs3", StringComparison.OrdinalIgnoreCase) ||
                fsType.Equals("exfat", StringComparison.OrdinalIgnoreCase) ||
                fsType.Equals("vfat", StringComparison.OrdinalIgnoreCase) ||
                fsType.Equals("cifs", StringComparison.OrdinalIgnoreCase) ||
                fsType.Equals("nfs", StringComparison.OrdinalIgnoreCase) ||
                fsType.Equals("nfs4", StringComparison.OrdinalIgnoreCase);

            if (!isRoot && !isBlockOrNetworkDevice)
            {
                continue;
            }

            if (!seenMountPoints.Add(mountPoint))
            {
                continue;
            }

            bool isExternalOrData = !isRoot;
            var item = new RemoteDriveItem
            {
                Device = device,
                FileSystem = fsType,
                MountPoint = mountPoint,
                DisplayName = BuildDriveDisplayName(mountPoint, device, fsType, isRoot),
                IsExternalOrDataDrive = isExternalOrData,
                TotalBytes = totalKb * 1024L,
                UsedBytes = usedKb * 1024L,
                AvailableBytes = availKb * 1024L
            };

            // Avoid duplicate bind-mounts of the exact same block device; prefer the cleanest/external path
            if (device.StartsWith("/dev/", StringComparison.Ordinal))
            {
                if (seenDevices.TryGetValue(device, out var existing))
                {
                    if (GetDrivePriority(item) < GetDrivePriority(existing) ||
                        (GetDrivePriority(item) == GetDrivePriority(existing) && item.MountPoint.Length < existing.MountPoint.Length))
                    {
                        drives.Remove(existing);
                        seenDevices[device] = item;
                        drives.Add(item);
                    }
                    continue;
                }
                seenDevices[device] = item;
            }

            drives.Add(item);
        }

        // Strictly keep ONLY external / data drives (never expose root system drive "/")
        return drives
            .Where(d => d.IsExternalOrDataDrive)
            .OrderBy(GetDrivePriority)
            .ThenByDescending(d => d.TotalBytes)
            .ThenBy(d => d.MountPoint, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool IsIgnoredSystemMount(string mountPoint)
    {
        if (mountPoint == "/") return false;
        return mountPoint.Equals("/boot", StringComparison.Ordinal) ||
               mountPoint.StartsWith("/boot/", StringComparison.Ordinal) ||
               mountPoint.StartsWith("/snap/", StringComparison.Ordinal) ||
               mountPoint.StartsWith("/sys/", StringComparison.Ordinal) ||
               mountPoint.StartsWith("/proc/", StringComparison.Ordinal) ||
               mountPoint.StartsWith("/dev/", StringComparison.Ordinal) ||
               mountPoint.StartsWith("/var/lib/docker/", StringComparison.Ordinal) ||
               mountPoint.StartsWith("/var/lib/containerd/", StringComparison.Ordinal) ||
               mountPoint.StartsWith("/run/docker/", StringComparison.Ordinal) ||
               mountPoint.StartsWith("/run/user/", StringComparison.Ordinal);
    }

    private static int GetDrivePriority(RemoteDriveItem drive)
    {
        if (!drive.IsExternalOrDataDrive) return 100; // System root drive last so external drives come first

        string mp = drive.MountPoint.ToLowerInvariant();
        if (mp.StartsWith("/media/", StringComparison.Ordinal) ||
            mp.StartsWith("/run/media/", StringComparison.Ordinal) ||
            mp.StartsWith("/mnt/", StringComparison.Ordinal))
        {
            return 0; // Highest priority: explicitly mounted external drives
        }

        if (drive.FileSystem.Equals("fuseblk", StringComparison.OrdinalIgnoreCase) ||
            drive.FileSystem.Equals("ntfs", StringComparison.OrdinalIgnoreCase) ||
            drive.FileSystem.Equals("ntfs3", StringComparison.OrdinalIgnoreCase) ||
            drive.FileSystem.Equals("exfat", StringComparison.OrdinalIgnoreCase))
        {
            return 1; // Windows-formatted external drives
        }

        if (mp.Contains("disk") || mp.Contains("data") || mp.Contains("hdd") ||
            mp.Contains("ssd") || mp.Contains("usb") || mp.Contains("storage") ||
            mp.Contains("volume") || mp.Contains("nas") || mp.Contains("ext"))
        {
            return 2;
        }

        return 10; // Other physical data partitions (e.g. /home, /www)
    }

    private static string BuildDriveDisplayName(string mountPoint, string device, string fsType, bool isRoot)
    {
        if (isRoot)
        {
            return "系统盘 (/)";
        }

        var segments = mountPoint.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string leaf = segments.Length > 0 ? segments[^1] : Path.GetFileName(device);

        string mpLower = mountPoint.ToLowerInvariant();
        bool looksExternal =
            mpLower.StartsWith("/mnt/", StringComparison.Ordinal) ||
            mpLower.StartsWith("/media/", StringComparison.Ordinal) ||
            mpLower.StartsWith("/run/media/", StringComparison.Ordinal) ||
            fsType.Equals("fuseblk", StringComparison.OrdinalIgnoreCase) ||
            fsType.Equals("ntfs", StringComparison.OrdinalIgnoreCase) ||
            fsType.Equals("ntfs3", StringComparison.OrdinalIgnoreCase) ||
            fsType.Equals("exfat", StringComparison.OrdinalIgnoreCase);

        return looksExternal ? $"外接硬盘 ({leaf})" : $"数据盘 ({leaf})";
    }

    public async Task<List<RemoteFileItem>> ListDirectoryAsync(string remotePath, CancellationToken ct)
    {
        return await _sshService.ExecuteSftpWithReconnectAsync(sftp =>
        {
            string normalized = NormalizeRemotePath(remotePath);
            var entries = sftp.ListDirectory(normalized);
            var result = new List<RemoteFileItem>();

            foreach (var entry in entries)
            {
                if (IsHiddenOrSystemEntry(entry.Name))
                {
                    continue;
                }

                result.Add(new RemoteFileItem
                {
                    Name = entry.Name,
                    FullPath = CombineRemotePath(normalized, entry.Name),
                    IsDirectory = entry.IsDirectory,
                    SizeBytes = entry.IsDirectory ? 0 : entry.Length,
                    LastModified = entry.LastWriteTime
                });
            }

            return result
                .OrderByDescending(x => x.IsDirectory)
                .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }, ct).ConfigureAwait(false);
    }

    private static bool IsHiddenOrSystemEntry(string name)
    {
        if (string.IsNullOrEmpty(name)) return true;
        if (name.StartsWith('.') || name.StartsWith('$')) return true;
        return HiddenSystemNames.Contains(name);
    }

    public async Task<(byte[] Bytes, bool IsTruncated)> ReadTextPreviewAsync(
        string remotePath,
        int maxBytes,
        CancellationToken ct)
    {
        using var sftp = await _sshService.OpenDedicatedTransferClientAsync(ct).ConfigureAwait(false);
        await using var remoteStream = sftp.OpenRead(remotePath);

        int limit = Math.Max(1024, maxBytes);
        var buffer = new byte[Math.Min(limit + 1, 64 * 1024)];
        using var ms = new MemoryStream();
        int totalRead = 0;

        while (totalRead < limit + 1)
        {
            ct.ThrowIfCancellationRequested();
            int toRead = Math.Min(buffer.Length, limit + 1 - totalRead);
            int read = await remoteStream.ReadAsync(buffer.AsMemory(0, toRead), ct).ConfigureAwait(false);
            if (read <= 0) break;

            ms.Write(buffer, 0, read);
            totalRead += read;
        }

        bool isTruncated = totalRead > limit;
        var all = ms.ToArray();
        if (isTruncated)
        {
            return (all[..limit], true);
        }

        return (all, false);
    }

    public async Task DownloadToTempFileAsync(
        RemoteFileItem remoteFile,
        string localTargetPath,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(localTargetPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempPart = $"{localTargetPath}.{Guid.NewGuid():N}.part";
        try
        {
            using (var sftp = await _sshService.OpenDedicatedTransferClientAsync(ct).ConfigureAwait(false))
            {
                await using var remoteStream = sftp.OpenRead(remoteFile.FullPath);
                await using var localStream = new FileStream(
                    tempPart,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None,
                    BufferSize,
                    useAsync: true);

                long fileSize = remoteFile.SizeBytes > 0 ? remoteFile.SizeBytes : remoteStream.Length;
                long totalBytes = Math.Max(1, fileSize);
                long transferred = 0;
                var buffer = new byte[BufferSize];
                var sw = Stopwatch.StartNew();
                long lastReportMs = -200;

                int bytesRead;
                while ((bytesRead = await remoteStream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
                {
                    await localStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct).ConfigureAwait(false);
                    transferred += bytesRead;

                    long nowMs = sw.ElapsedMilliseconds;
                    if (nowMs - lastReportMs >= 80 || transferred >= fileSize)
                    {
                        lastReportMs = nowMs;
                        progress?.Report(fileSize == 0 ? 100 : Math.Clamp((double)transferred / totalBytes * 100.0, 0, 100));
                    }
                }

                if (fileSize == 0)
                {
                    progress?.Report(100);
                }

                await localStream.FlushAsync(ct).ConfigureAwait(false);
            }

            File.Move(tempPart, localTargetPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPart)) File.Delete(tempPart);
            }
            catch { }
            throw;
        }
    }

    public async Task<string> ResolveWorkingDirectoryAsync(string? preferredPath, CancellationToken ct)
    {
        return await _sshService.ExecuteSftpWithReconnectAsync(sftp =>
        {
            if (!string.IsNullOrWhiteSpace(preferredPath))
            {
                var trimmed = NormalizeRemotePath(preferredPath);
                if (sftp.Exists(trimmed))
                {
                    return trimmed;
                }
            }

            return NormalizeRemotePath(sftp.WorkingDirectory);
        }, ct).ConfigureAwait(false);
    }

    public async Task CreateDirectoryAsync(string parentRemotePath, string folderName, CancellationToken ct)
    {
        string cleanName = folderName.Trim();
        if (string.IsNullOrEmpty(cleanName) ||
            cleanName is "." or ".." ||
            cleanName.Contains('/') ||
            cleanName.Contains('\\'))
        {
            throw new InvalidOperationException("文件夹名称无效，不能包含斜杠或为 . / ..");
        }

        string targetPath = CombineRemotePath(NormalizeRemotePath(parentRemotePath), cleanName);
        await _sshService.ExecuteSftpWithReconnectAsync(sftp =>
        {
            sftp.CreateDirectory(targetPath);
            return true;
        }, ct).ConfigureAwait(false);
    }

    public async Task DeleteItemAsync(RemoteFileItem item, CancellationToken ct)
    {
        string normalized = NormalizeRemotePath(item.FullPath);
        if (normalized == "/")
        {
            throw new InvalidOperationException("不能删除根目录 /。");
        }

        await _sshService.ExecuteSftpWithReconnectAsync(sftp =>
        {
            if (item.IsDirectory)
            {
                DeleteDirectoryRecursive(sftp, normalized, ct);
            }
            else
            {
                sftp.DeleteFile(normalized);
            }
            return true;
        }, ct).ConfigureAwait(false);
    }

    public async Task UploadPathsAsync(
        string[] localPaths,
        string remoteTargetDirectory,
        IProgress<TransferProgressInfo> progress,
        CancellationToken ct)
    {
        string baseRemote = NormalizeRemotePath(remoteTargetDirectory);
        var (uploadPlan, dirsToCreate) = await Task.Run(() =>
        {
            var files = new List<(string LocalFile, string RemoteFile, string DisplayName, long Size)>();
            var dirs = new List<string>();
            var enumOpts = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true
            };

            foreach (var rawPath in localPaths)
            {
                ct.ThrowIfCancellationRequested();
                if (File.Exists(rawPath))
                {
                    var fi = new FileInfo(rawPath);
                    files.Add((fi.FullName, CombineRemotePath(baseRemote, fi.Name), fi.Name, fi.Length));
                }
                else if (Directory.Exists(rawPath))
                {
                    var rootDir = new DirectoryInfo(rawPath);
                    string rootRemoteDir = CombineRemotePath(baseRemote, rootDir.Name);
                    dirs.Add(rootRemoteDir);

                    foreach (var subDir in rootDir.EnumerateDirectories("*", enumOpts))
                    {
                        string rel = Path.GetRelativePath(rootDir.FullName, subDir.FullName).Replace('\\', '/');
                        dirs.Add(CombineRemotePath(rootRemoteDir, rel));
                    }

                    foreach (var file in rootDir.EnumerateFiles("*", enumOpts))
                    {
                        string rel = Path.GetRelativePath(rootDir.FullName, file.FullName).Replace('\\', '/');
                        files.Add((file.FullName, CombineRemotePath(rootRemoteDir, rel), file.Name, file.Length));
                    }
                }
            }

            return (files, dirs);
        }, ct).ConfigureAwait(false);

        if (uploadPlan.Count == 0 && dirsToCreate.Count == 0)
        {
            return;
        }

        using var sftp = await _sshService.OpenDedicatedTransferClientAsync(ct).ConfigureAwait(false);

        // Ensure remote directories exist first (for dragged folders)
        foreach (var remoteDir in dirsToCreate)
        {
            ct.ThrowIfCancellationRequested();
            EnsureRemoteDirectoryExists(sftp, remoteDir);
        }

        int totalFiles = uploadPlan.Count;
        var buffer = new byte[BufferSize];

        for (int i = 0; i < totalFiles; i++)
        {
            ct.ThrowIfCancellationRequested();
            var task = uploadPlan[i];
            string queuePrefix = totalFiles > 1 ? $" ({i + 1}/{totalFiles})" : string.Empty;
            string title = $"正在上传 {task.DisplayName}{queuePrefix}";

            progress.Report(new TransferProgressInfo
            {
                IsActive = true,
                IsUpload = true,
                TitleText = title,
                SpeedText = "连接中...",
                Percent = 0
            });

            await using var localStream = new FileStream(
                task.LocalFile,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                BufferSize,
                useAsync: true);

            // Upload to a hidden same-directory .part temp file first, then atomically replace target
            // so cancelled or interrupted uploads never truncate or corrupt an existing remote file.
            string remoteTempPart = BuildRemoteTempPartPath(task.RemoteFile);
            bool tempCreated = false;

            try
            {
                {
                    await using var remoteStream = sftp.Open(remoteTempPart, FileMode.Create, FileAccess.Write);
                    tempCreated = true;

                    long totalBytes = Math.Max(1, task.Size);
                    long transferred = 0;
                    var sw = Stopwatch.StartNew();
                    long lastReportMs = 0;
                    long lastReportBytes = 0;

                    int bytesRead;
                    while ((bytesRead = await localStream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
                    {
                        await remoteStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct).ConfigureAwait(false);
                        transferred += bytesRead;

                        long nowMs = sw.ElapsedMilliseconds;
                        if (nowMs - lastReportMs >= 120 || transferred >= task.Size)
                        {
                            double dtSec = Math.Max(0.05, (nowMs - lastReportMs) / 1000.0);
                            double speed = (transferred - lastReportBytes) / dtSec;
                            lastReportMs = nowMs;
                            lastReportBytes = transferred;

                            progress.Report(new TransferProgressInfo
                            {
                                IsActive = true,
                                IsUpload = true,
                                TitleText = title,
                                SpeedText = FormatHelper.FormatSpeed(speed),
                                Percent = task.Size == 0 ? 100 : (double)transferred / totalBytes * 100.0
                            });
                        }
                    }

                    await remoteStream.FlushAsync(ct).ConfigureAwait(false);
                }

                ct.ThrowIfCancellationRequested();
                await Task.Run(() => ReplaceRemoteFileFromTemp(sftp, remoteTempPart, task.RemoteFile)).ConfigureAwait(false);
                tempCreated = false;

                if (task.Size == 0)
                {
                    progress.Report(new TransferProgressInfo
                    {
                        IsActive = true,
                        IsUpload = true,
                        TitleText = title,
                        SpeedText = "0 KB/s",
                        Percent = 100
                    });
                }
            }
            catch
            {
                if (tempCreated)
                {
                    TryDeleteRemoteTempFile(sftp, remoteTempPart);
                }
                throw;
            }
        }
    }

    public async Task<string> DownloadFileAsync(
        RemoteFileItem remoteFile,
        string localDownloadDirectory,
        IProgress<TransferProgressInfo> progress,
        CancellationToken ct)
    {
        string safeFileName = remoteFile.Name?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(safeFileName) ||
            safeFileName is "." or ".." ||
            safeFileName.Contains('/') ||
            safeFileName.Contains('\\') ||
            Path.GetFileName(safeFileName) != safeFileName ||
            safeFileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new InvalidOperationException($"远程文件名包含非法字符，已阻止下载：{remoteFile.Name}");
        }

        Directory.CreateDirectory(localDownloadDirectory);
        string fullDownloadRoot = Path.GetFullPath(localDownloadDirectory);
        if (!fullDownloadRoot.EndsWith(Path.DirectorySeparatorChar))
        {
            fullDownloadRoot += Path.DirectorySeparatorChar;
        }
        string localPath = Path.GetFullPath(Path.Combine(fullDownloadRoot, safeFileName));
        if (!localPath.StartsWith(fullDownloadRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("检测到非法下载路径，已阻止写入。");
        }

        string tempPart = $"{localPath}.{Guid.NewGuid():N}.part";
        string title = $"正在下载 {safeFileName}";

        progress.Report(new TransferProgressInfo
        {
            IsActive = true,
            IsUpload = false,
            TitleText = title,
            SpeedText = "连接中...",
            Percent = 0
        });

        try
        {
            using (var sftp = await _sshService.OpenDedicatedTransferClientAsync(ct).ConfigureAwait(false))
            {
                await using var remoteStream = sftp.OpenRead(remoteFile.FullPath);
                await using var localStream = new FileStream(
                    tempPart,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None,
                    BufferSize,
                    useAsync: true);

                long fileSize = remoteFile.SizeBytes > 0 ? remoteFile.SizeBytes : remoteStream.Length;
                long totalBytes = Math.Max(1, fileSize);
                long transferred = 0;
                var buffer = new byte[BufferSize];
                var sw = Stopwatch.StartNew();
                long lastReportMs = 0;
                long lastReportBytes = 0;

                int bytesRead;
                while ((bytesRead = await remoteStream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
                {
                    await localStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct).ConfigureAwait(false);
                    transferred += bytesRead;

                    long nowMs = sw.ElapsedMilliseconds;
                    if (nowMs - lastReportMs >= 120 || transferred >= fileSize)
                    {
                        double dtSec = Math.Max(0.05, (nowMs - lastReportMs) / 1000.0);
                        double speed = (transferred - lastReportBytes) / dtSec;
                        lastReportMs = nowMs;
                        lastReportBytes = transferred;

                        progress.Report(new TransferProgressInfo
                        {
                            IsActive = true,
                            IsUpload = false,
                            TitleText = title,
                            SpeedText = FormatHelper.FormatSpeed(speed),
                            Percent = fileSize == 0 ? 100 : (double)transferred / totalBytes * 100.0
                        });
                    }
                }

                await localStream.FlushAsync(ct).ConfigureAwait(false);
                if (fileSize == 0)
                {
                    progress.Report(new TransferProgressInfo
                    {
                        IsActive = true,
                        IsUpload = false,
                        TitleText = title,
                        SpeedText = "0 KB/s",
                        Percent = 100
                    });
                }
            }

            File.Move(tempPart, localPath, overwrite: true);
            return localPath;
        }
        catch
        {
            try
            {
                if (File.Exists(tempPart)) File.Delete(tempPart);
            }
            catch { }
            throw;
        }
    }

    private static string BuildRemoteTempPartPath(string remoteFilePath)
    {
        string normalized = NormalizeRemotePath(remoteFilePath);
        string parentDir = GetParentRemotePath(normalized);
        int lastSlash = normalized.LastIndexOf('/');
        string fileName = lastSlash >= 0 ? normalized[(lastSlash + 1)..] : normalized;

        string idSuffix = $".{Guid.NewGuid():N}.part";
        string candidateName = $".{fileName}{idSuffix}";
        string tempName = Encoding.UTF8.GetByteCount(candidateName) <= 250
            ? candidateName
            : $".micadesk-{Guid.NewGuid():N}.part";

        return CombineRemotePath(parentDir, tempName);
    }

    private static void ReplaceRemoteFileFromTemp(SftpClient sftp, string tempRemotePath, string targetRemotePath)
    {
        try
        {
            // OpenSSH atomic POSIX rename (overwrites existing target in a single syscall).
            sftp.RenameFile(tempRemotePath, targetRemotePath, isPosix: true);
            return;
        }
        catch (Exception ex) when (
            ex is not SshConnectionException
            and not SshOperationTimeoutException
            and not SftpPermissionDeniedException
            and not ObjectDisposedException)
        {
            // Fallback for SFTP v3 servers that do not support posix-rename@openssh.com.
            if (sftp.Exists(targetRemotePath))
            {
                sftp.DeleteFile(targetRemotePath);
            }
            sftp.RenameFile(tempRemotePath, targetRemotePath);
        }
    }

    private static void TryDeleteRemoteTempFile(SftpClient sftp, string remoteTempPath)
    {
        try
        {
            if (sftp.IsConnected)
            {
                sftp.DeleteFile(remoteTempPath);
            }
        }
        catch
        {
            // Best-effort cleanup; never mask the original cancellation or transfer error.
        }
    }

    private static void EnsureRemoteDirectoryExists(SftpClient sftp, string remoteDir)
    {
        var normalized = NormalizeRemotePath(remoteDir);
        if (sftp.Exists(normalized))
        {
            return;
        }

        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string current = "";
        foreach (var seg in segments)
        {
            current += "/" + seg;
            if (!sftp.Exists(current))
            {
                try
                {
                    sftp.CreateDirectory(current);
                }
                catch (SftpPathNotFoundException)
                {
                    throw;
                }
                catch
                {
                    if (!sftp.Exists(current)) throw;
                }
            }
        }
    }

    private static void DeleteDirectoryRecursive(SftpClient sftp, string remoteDir, CancellationToken ct)
    {
        foreach (var entry in sftp.ListDirectory(remoteDir))
        {
            ct.ThrowIfCancellationRequested();
            if (entry.Name is "." or "..") continue;

            if (entry.IsSymbolicLink)
            {
                sftp.DeleteFile(entry.FullName);
            }
            else if (entry.IsDirectory)
            {
                DeleteDirectoryRecursive(sftp, entry.FullName, ct);
            }
            else
            {
                sftp.DeleteFile(entry.FullName);
            }
        }

        sftp.DeleteDirectory(remoteDir);
    }

    public static string NormalizeRemotePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "/";
        }

        string p = path.Trim().Replace('\\', '/');
        while (p.Contains("//", StringComparison.Ordinal))
        {
            p = p.Replace("//", "/", StringComparison.Ordinal);
        }

        if (!p.StartsWith('/'))
        {
            p = "/" + p;
        }

        if (p.Length > 1 && p.EndsWith('/'))
        {
            p = p.TrimEnd('/');
        }

        return p;
    }

    public static string CombineRemotePath(string baseDir, string child)
    {
        string normBase = NormalizeRemotePath(baseDir);
        string cleanChild = child.Trim().Replace('\\', '/').TrimStart('/');
        return normBase == "/" ? "/" + cleanChild : normBase + "/" + cleanChild;
    }

    public static string GetParentRemotePath(string path)
    {
        string norm = NormalizeRemotePath(path);
        if (norm == "/") return "/";
        int idx = norm.LastIndexOf('/');
        return idx <= 0 ? "/" : norm[..idx];
    }
}
