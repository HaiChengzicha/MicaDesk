using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using MicaDesk.Helpers;
using MicaDesk.Models;
using MicaDesk.Services;

namespace MicaDesk.ViewModels;

public sealed class BreadcrumbSegment
{
    public string Label { get; init; } = string.Empty;
    public string FullPath { get; init; } = "/";
    public bool IsLast { get; init; }
    public bool IsCloudRoot { get; init; }
}

public sealed partial class ServerSlotItem : ObservableObject
{
    public string Id { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string HostSummary { get; init; } = string.Empty;

    [ObservableProperty]
    private bool _isActive;
}

public partial class ServerViewModel : ObservableObject, IDisposable
{
    private readonly SettingsService _settingsService;
    private readonly ServerProfileStorageService _profileStorage;
    private readonly CredentialVault _vault;
    private readonly SshConnectionService _sshService;
    private readonly ServerMonitorService _monitorService;
    private readonly SftpTransferService _transferService;
    private readonly MainViewModel _mainViewModel;

    private readonly DispatcherTimer _monitorTimer;
    private readonly SemaphoreSlim _transferQueueLock = new(1, 1);

    private ServerProfileStore _store;
    private ServerProfile _profile;
    private bool _isAddingNewServer;
    private readonly List<RemoteFileItem> _allCurrentDirectoryItems = [];
    private CancellationTokenSource? _monitorCts;
    private CancellationTokenSource? _transferCts;
    private CancellationTokenSource? _hideTransferCts;
    private bool _isMonitorPollingAllowed;
    private bool _isMonitorSampling;
    private bool _hasLoadedInitialDirectory;
    private bool _isLoadingInitialDirectory;
    private int _dirLoadVersion;
    private int _inlineNoticeVersion;
    private int _deleteConfirmVersion;
    private volatile bool _disposed;

    public event Action<RemoteFileItem>? RequestPreviewFile;

    public ObservableCollection<ServerSlotItem> ServerSlots { get; } = [];
    public ObservableCollection<RemoteDriveItem> RemoteDrives { get; } = [];
    public ObservableCollection<BreadcrumbSegment> Breadcrumbs { get; } = [];
    public ObservableCollection<RemoteFileItem> RemoteFiles { get; } = [];

    [ObservableProperty]
    private bool _canAddSecondServer = true;

    [ObservableProperty]
    private bool _canDeleteEditingServer;

    [ObservableProperty]
    private string _configHeaderTitle = "服务器连接设置";

    [ObservableProperty]
    private bool _hasExternalDrives;

    [ObservableProperty]
    private bool _hasMultipleDrives;

    [ObservableProperty]
    private string _currentDriveSummaryText = string.Empty;

    [ObservableProperty]
    private double _currentDriveUsagePercent;

    [ObservableProperty]
    private string _diskCardTitle = "外接硬盘";

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    // View mode: Config inline panel vs Monitor + SFTP browser
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMainBrowserVisible))]
    private bool _isConfigMode;

    public bool IsMainBrowserVisible => !IsConfigMode;

    [ObservableProperty]
    private bool _canCancelConfig;

    // Monitor header & collapsible body
    [ObservableProperty]
    private bool _isMonitorCollapsed;

    [ObservableProperty]
    private bool _isOnline;

    [ObservableProperty]
    private bool _isConnecting;

    [ObservableProperty]
    private bool _isOfflineError;

    [ObservableProperty]
    private string _serverAliasDisplay = "未配置服务器";

    [ObservableProperty]
    private string _latencyText = "--";

    [ObservableProperty]
    private string _uptimeText = string.Empty;

    [ObservableProperty]
    private double _cpuPercent;

    [ObservableProperty]
    private string _cpuPercentText = "--%";

    [ObservableProperty]
    private string _cpuCoresText = "-- 核";

    [ObservableProperty]
    private double _memPercent;

    [ObservableProperty]
    private string _memPercentText = "--%";

    [ObservableProperty]
    private string _memDetailText = "-- / -- G";

    [ObservableProperty]
    private double _diskPercent;

    [ObservableProperty]
    private string _diskPercentText = "--%";

    [ObservableProperty]
    private string _diskDetailText = "-- / -- G";

    [ObservableProperty]
    private string _loadText = "负载 --";

    [ObservableProperty]
    private string _netSpeedText = "↑ --  ↓ --";

    [ObservableProperty]
    private string _connectionErrorBanner = string.Empty;

    [ObservableProperty]
    private bool _hasConnectionError;

    // SFTP browser state
    [ObservableProperty]
    private string _currentRemotePath = "/";

    [ObservableProperty]
    private bool _isLoadingDirectory;

    [ObservableProperty]
    private bool _isEmptyDirectory;

    [ObservableProperty]
    private string _emptyDirectoryText = "当前目录为空";

    [ObservableProperty]
    private bool _isCreatingFolder;

    [ObservableProperty]
    private string _newFolderName = string.Empty;

    [ObservableProperty]
    private string _inlineNoticeText = string.Empty;

    [ObservableProperty]
    private bool _hasInlineNotice;

    // Inline config form fields
    [ObservableProperty]
    private string _editAlias = string.Empty;

    [ObservableProperty]
    private string _editHost = string.Empty;

    [ObservableProperty]
    private string _editPortText = "22";

    [ObservableProperty]
    private string _editUsername = "root";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPrivateKeyAuth))]
    [NotifyPropertyChangedFor(nameof(IsPasswordAuth))]
    private ServerAuthType _editAuthType = ServerAuthType.PrivateKey;

    public bool IsPrivateKeyAuth
    {
        get => EditAuthType == ServerAuthType.PrivateKey;
        set
        {
            if (value) EditAuthType = ServerAuthType.PrivateKey;
        }
    }

    public bool IsPasswordAuth
    {
        get => EditAuthType == ServerAuthType.Password;
        set
        {
            if (value) EditAuthType = ServerAuthType.Password;
        }
    }

    [ObservableProperty]
    private string _editPrivateKeyPath = string.Empty;

    [ObservableProperty]
    private string _editRemotePath = string.Empty;

    [ObservableProperty]
    private string _editLocalDownloadPath = string.Empty;

    [ObservableProperty]
    private bool _hasSavedPassword;

    [ObservableProperty]
    private bool _hasSavedPassphrase;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TestButtonText))]
    [NotifyPropertyChangedFor(nameof(CanTestConnection))]
    private bool _isTestingConnection;

    public string TestButtonText => IsTestingConnection ? "测试中..." : "测试连接";
    public bool CanTestConnection => !IsTestingConnection;

    [ObservableProperty]
    private string _configStatusMessage = string.Empty;

    [ObservableProperty]
    private bool _hasConfigStatusMessage;

    [ObservableProperty]
    private bool _isConfigStatusError;

    // Set by ServerView.xaml.cs from PasswordBox so secrets never bind as plain strings in XAML
    public Func<string>? ReadPasswordInput { get; set; }
    public Func<string>? ReadPassphraseInput { get; set; }
    public Action? ClearSecretBoxes { get; set; }
    public Func<IDisposable>? BeginDialogGuard { get; set; }

    public ServerViewModel(
        SettingsService settingsService,
        ServerProfileStorageService profileStorage,
        CredentialVault vault,
        SshConnectionService sshService,
        ServerMonitorService monitorService,
        SftpTransferService transferService,
        MainViewModel mainViewModel)
    {
        _settingsService = settingsService;
        _profileStorage = profileStorage;
        _vault = vault;
        _sshService = sshService;
        _monitorService = monitorService;
        _transferService = transferService;
        _mainViewModel = mainViewModel;

        _isMonitorCollapsed = _settingsService.Current.IsServerMonitorCollapsed;
        _store = _profileStorage.LoadStore();
        _profile = _store.Profiles.FirstOrDefault(p => p.Id == _store.ActiveProfileId)
            ?? _store.Profiles.FirstOrDefault()
            ?? new ServerProfile();
        _sshService.SetActiveProfile(_profile);
        RebuildServerSlots();

        _monitorTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(4)
        };
        _monitorTimer.Tick += async (_, _) => await PollMonitorTickAsync();

        _mainViewModel.RequestCancelTransfer += CancelCurrentTransfer;
        _mainViewModel.RequestRefreshServerFromStatusBar += OnRefreshServerFromStatusBar;

        LoadFormFromProfile();

        if (!_profile.IsConfigured)
        {
            IsConfigMode = true;
            CanCancelConfig = false;
            ServerAliasDisplay = "未配置服务器";
            _mainViewModel.UpdateServerStatusBar("未配置服务器", $"{_mainViewModel.ToggleHotkeyText} 呼出", false, false, false);
        }
        else
        {
            IsConfigMode = false;
            CanCancelConfig = true;
            ServerAliasDisplay = _profile.DisplayName;
            CurrentRemotePath = string.IsNullOrWhiteSpace(_profile.DefaultRemotePath)
                ? "/"
                : SftpTransferService.NormalizeRemotePath(_profile.DefaultRemotePath);
            RebuildBreadcrumbs(CurrentRemotePath);
            _mainViewModel.UpdateServerStatusBar($"{_profile.DisplayName} · 待连接", "点击连接", false, false, false);
        }
    }

    partial void OnIsMonitorCollapsedChanged(bool value)
    {
        _settingsService.Current.IsServerMonitorCollapsed = value;
        _settingsService.Save();
    }

    partial void OnSearchQueryChanged(string value)
    {
        ApplySearchFilter();
    }

    /// <summary>
    /// Strictly controls background polling: ONLY runs when drawer is open AND on Server tab.
    /// When collapsed or on Schedule tab, stops polling completely and keeps cached metrics on status bar.
    /// </summary>
    private async void OnRefreshServerFromStatusBar()
    {
        if (!_disposed && _profile.IsConfigured && !IsConfigMode)
        {
            await RefreshAllAsync();
        }
    }

    public void SetMonitoringActive(bool active)
    {
        if (_disposed) return;
        _isMonitorPollingAllowed = active && _profile.IsConfigured && !IsConfigMode;

        if (_isMonitorPollingAllowed)
        {
            if (!_monitorTimer.IsEnabled)
            {
                _monitorTimer.Start();
            }
            _ = ActivateServerTabAsync();
        }
        else
        {
            _monitorTimer.Stop();
            try { _monitorCts?.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    private async Task ActivateServerTabAsync()
    {
        if (!_profile.IsConfigured || IsConfigMode)
        {
            return;
        }

        // Kick off an immediate metrics sample (and a 1s follow-up if baseline wasn't primed yet)
        bool needsSecondSample = CpuPercentText == "--%";
        await PollMonitorTickAsync();

        if (!_hasLoadedInitialDirectory)
        {
            await LoadInitialDirectoryAsync();
        }

        if (needsSecondSample && _isMonitorPollingAllowed && IsOnline)
        {
            await Task.Delay(1000);
            if (_isMonitorPollingAllowed)
            {
                await PollMonitorTickAsync();
            }
        }
    }

    [RelayCommand]
    private void ToggleMonitorCollapsed()
    {
        IsMonitorCollapsed = !IsMonitorCollapsed;
    }

    private void RebuildServerSlots()
    {
        var configured = _store.Profiles.Where(p => p.IsConfigured).Take(ServerProfileStorageService.MaxProfiles).ToList();
        ServerSlots.Clear();
        foreach (var p in configured)
        {
            ServerSlots.Add(new ServerSlotItem
            {
                Id = p.Id,
                DisplayName = p.DisplayName,
                HostSummary = $"{p.Username}@{p.Host}:{p.Port}",
                IsActive = string.Equals(p.Id, _profile.Id, StringComparison.Ordinal)
            });
        }
        CanAddSecondServer = configured.Count < ServerProfileStorageService.MaxProfiles;
    }

    [RelayCommand]
    private async Task SelectServerSlotAsync(ServerSlotItem? slot)
    {
        if (slot == null) return;
        var target = _store.Profiles.FirstOrDefault(p => p.Id == slot.Id);
        if (target == null) return;

        bool alreadyActive = string.Equals(target.Id, _profile.Id, StringComparison.Ordinal);
        if (alreadyActive && !IsConfigMode) return;

        _isAddingNewServer = false;
        CancelCurrentTransfer();
        _monitorTimer.Stop();
        try { _monitorCts?.Cancel(); } catch (ObjectDisposedException) { }
        await _sshService.DisconnectAllAsync();

        _store = _profileStorage.SetActiveProfile(target.Id);
        _profile = target;
        _sshService.SetActiveProfile(_profile);
        _monitorService.ResetBaselines();
        RebuildServerSlots();
        LoadFormFromProfile();

        ResetRuntimeViewState();
        ServerAliasDisplay = _profile.DisplayName;
        CanCancelConfig = true;
        IsConfigMode = false;
        _hasLoadedInitialDirectory = false;

        CurrentRemotePath = string.IsNullOrWhiteSpace(_profile.DefaultRemotePath)
            ? string.Empty
            : SftpTransferService.NormalizeRemotePath(_profile.DefaultRemotePath);
        RebuildBreadcrumbs(CurrentRemotePath);

        SetMonitoringActive(_mainViewModel.IsDrawerOpen && _mainViewModel.IsServerTabActive);
        if (!_isMonitorPollingAllowed)
        {
            await RefreshAllAsync();
        }
    }

    private void ResetRuntimeViewState()
    {
        IsOnline = false;
        IsConnecting = false;
        IsOfflineError = false;
        HasConnectionError = false;
        ConnectionErrorBanner = string.Empty;
        LatencyText = "--";
        UptimeText = "--";
        CpuPercent = 0;
        CpuPercentText = "--%";
        MemPercent = 0;
        MemPercentText = "--%";
        MemDetailText = "-- / -- G";
        DiskPercent = 0;
        DiskPercentText = "--%";
        DiskDetailText = "-- / -- G";
        LoadText = "负载 --";
        NetSpeedText = "↑ --  ↓ --";
        _allCurrentDirectoryItems.Clear();
        RemoteFiles.Clear();
        RemoteDrives.Clear();
        HasExternalDrives = false;
        HasMultipleDrives = false;
        CurrentDriveSummaryText = string.Empty;
        CurrentDriveUsagePercent = 0;
        SearchQuery = string.Empty;
    }

    [RelayCommand]
    private void OpenAddServer()
    {
        if (!CanAddSecondServer)
        {
            ShowInlineNotice("最多支持添加 2 台服务器");
            return;
        }

        _isAddingNewServer = true;
        EditAlias = ServerSlots.Count == 0 ? "服务器 1" : "服务器 2";
        EditHost = string.Empty;
        EditPortText = "22";
        EditUsername = "root";
        EditAuthType = ServerAuthType.PrivateKey;
        EditPrivateKeyPath = string.Empty;
        EditRemotePath = string.Empty;
        EditLocalDownloadPath = ServerProfile.GetSystemDownloadsPath();
        HasSavedPassword = false;
        HasSavedPassphrase = false;
        ClearSecretBoxes?.Invoke();

        ConfigHeaderTitle = $"添加服务器（{ServerSlots.Count + 1}/{ServerProfileStorageService.MaxProfiles}）";
        CanCancelConfig = _profile.IsConfigured;
        CanDeleteEditingServer = false;
        ConfigStatusMessage = string.Empty;
        HasConfigStatusMessage = false;
        IsConfigMode = true;
        _isMonitorPollingAllowed = false;
        _monitorTimer.Stop();
        try { _monitorCts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    [RelayCommand]
    private void OpenConfig()
    {
        _isAddingNewServer = false;
        LoadFormFromProfile();
        ConfigHeaderTitle = _profile.IsConfigured ? $"编辑服务器 · {_profile.DisplayName}" : "服务器连接设置";
        CanCancelConfig = _profile.IsConfigured;
        CanDeleteEditingServer = _profile.IsConfigured;
        ConfigStatusMessage = string.Empty;
        HasConfigStatusMessage = false;
        IsConfigMode = true;
        _isMonitorPollingAllowed = false;
        _monitorTimer.Stop();
        try { _monitorCts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    [RelayCommand]
    private void CancelConfig()
    {
        if (!_profile.IsConfigured)
        {
            return;
        }

        _isAddingNewServer = false;
        LoadFormFromProfile();
        IsConfigMode = false;
        SetMonitoringActive(_mainViewModel.IsDrawerOpen && _mainViewModel.IsServerTabActive);
    }

    [RelayCommand]
    private void BrowsePrivateKey()
    {
        using var _ = BeginDialogGuard?.Invoke();
        var sshDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
        var dialog = new OpenFileDialog
        {
            Title = "选择 SSH 私钥文件",
            Filter = "SSH 私钥 (*.pem;*.key;id_*;*)|*.*",
            InitialDirectory = Directory.Exists(sshDir) ? sshDir : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };

        if (dialog.ShowDialog() == true)
        {
            EditPrivateKeyPath = dialog.FileName;
        }
    }

    [RelayCommand]
    private void BrowseDownloadFolder()
    {
        using var _ = BeginDialogGuard?.Invoke();
        var dialog = new OpenFolderDialog
        {
            Title = "选择本地默认下载目录",
            InitialDirectory = Directory.Exists(EditLocalDownloadPath)
                ? EditLocalDownloadPath
                : ServerProfile.GetSystemDownloadsPath()
        };

        if (dialog.ShowDialog() == true)
        {
            EditLocalDownloadPath = dialog.FolderName;
        }
    }

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        await TestConnectionWithSecretsAsync(
            ReadPasswordInput?.Invoke(),
            ReadPassphraseInput?.Invoke());
    }

    public async Task TestConnectionWithSecretsAsync(string? plainPasswordInput, string? plainPassphraseInput)
    {
        if (!TryBuildDraftProfile(plainPasswordInput, plainPassphraseInput, out var draft, out var plainPwd, out var plainPass, out var error))
        {
            ShowConfigStatus(error, isError: true);
            return;
        }

        IsTestingConnection = true;
        ShowConfigStatus("正在建立 SSH 连接...", isError: false);

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var (latencyMs, homeDir) = await _sshService.TestConnectionAsync(
                draft,
                string.IsNullOrEmpty(plainPwd) ? null : plainPwd,
                string.IsNullOrEmpty(plainPass) ? null : plainPass,
                cts.Token);

            ShowConfigStatus($"连接成功 · 延迟 {latencyMs}ms（保存后将自动优先挂载外接硬盘）", isError: false);
        }
        catch (Exception ex)
        {
            ShowConfigStatus($"连接失败：{SimplifyError(ex)}", isError: true);
        }
        finally
        {
            IsTestingConnection = false;
        }
    }

    [RelayCommand]
    private async Task SaveAndConnectAsync()
    {
        await SaveAndConnectWithSecretsAsync(
            ReadPasswordInput?.Invoke(),
            ReadPassphraseInput?.Invoke());
    }

    public async Task SaveAndConnectWithSecretsAsync(string? plainPasswordInput, string? plainPassphraseInput)
    {
        if (!TryBuildDraftProfile(plainPasswordInput, plainPassphraseInput, out var draft, out var plainPwd, out var plainPass, out var error))
        {
            ShowConfigStatus(error, isError: true);
            return;
        }

        // Encrypt new credentials with Windows DPAPI (only reuse old secret if editing same endpoint)
        bool sameEndpoint = !_isAddingNewServer &&
                            string.Equals(_profile.Host?.Trim(), draft.Host?.Trim(), StringComparison.OrdinalIgnoreCase) &&
                            _profile.Port == draft.Port &&
                            string.Equals(_profile.Username?.Trim(), draft.Username?.Trim(), StringComparison.Ordinal);
        bool sameKeyPath = sameEndpoint && string.Equals(_profile.PrivateKeyPath?.Trim(), draft.PrivateKeyPath?.Trim(), StringComparison.OrdinalIgnoreCase);

        draft.EncryptedPassword = !string.IsNullOrEmpty(plainPwd)
            ? _vault.Protect(plainPwd)
            : (sameEndpoint ? _profile.EncryptedPassword : string.Empty);

        draft.EncryptedPassphrase = !string.IsNullOrEmpty(plainPass)
            ? _vault.Protect(plainPass)
            : (sameKeyPath ? _profile.EncryptedPassphrase : string.Empty);

        CancelCurrentTransfer();
        _isAddingNewServer = false;
        _profile = draft;
        _store = _profileStorage.UpsertProfile(_profile, setActive: true);
        _sshService.SetActiveProfile(_profile);
        _monitorService.ResetBaselines();
        await _sshService.DisconnectAllAsync();
        RebuildServerSlots();

        // Reset stale metrics from previous server so baseline priming runs cleanly
        ResetRuntimeViewState();

        ClearSecretBoxes?.Invoke();
        HasSavedPassword = !string.IsNullOrEmpty(_profile.EncryptedPassword);
        HasSavedPassphrase = !string.IsNullOrEmpty(_profile.EncryptedPassphrase);

        ServerAliasDisplay = _profile.DisplayName;
        CanCancelConfig = true;
        IsConfigMode = false;
        _hasLoadedInitialDirectory = false;

        CurrentRemotePath = string.IsNullOrWhiteSpace(_profile.DefaultRemotePath)
            ? string.Empty
            : SftpTransferService.NormalizeRemotePath(_profile.DefaultRemotePath);
        RebuildBreadcrumbs(CurrentRemotePath);

        SetMonitoringActive(_mainViewModel.IsDrawerOpen && _mainViewModel.IsServerTabActive);
        if (!_isMonitorPollingAllowed)
        {
            await RefreshAllAsync();
        }
    }

    [RelayCommand]
    private async Task RefreshAllAsync()
    {
        if (!_profile.IsConfigured || IsConfigMode)
        {
            return;
        }

        await PollMonitorTickAsync();
        await RefreshDrivesAsync();

        if (!HasExternalDrives)
        {
            _allCurrentDirectoryItems.Clear();
            RemoteFiles.Clear();
            IsEmptyDirectory = true;
            EmptyDirectoryText = "未检测到已挂载的外接硬盘，请检查服务器挂载后点击刷新";
            return;
        }

        if (string.IsNullOrWhiteSpace(CurrentRemotePath))
        {
            await LoadDirectoryAsync(RemoteDrives[0].MountPoint);
        }
        else
        {
            await LoadDirectoryAsync(CurrentRemotePath);
        }
    }

    [RelayCommand]
    private async Task OpenDriveAsync(RemoteDriveItem? drive)
    {
        if (drive == null) return;
        SearchQuery = string.Empty;
        await LoadDirectoryAsync(drive.MountPoint);
    }

    [RelayCommand]
    private async Task NavigateToBreadcrumbAsync(BreadcrumbSegment? segment)
    {
        if (segment == null) return;
        if (string.IsNullOrWhiteSpace(segment.FullPath)) return;
        SearchQuery = string.Empty;
        await LoadDirectoryAsync(segment.FullPath);
    }

    [RelayCommand]
    private async Task GoParentDirectoryAsync()
    {
        if (!HasExternalDrives || string.IsNullOrWhiteSpace(CurrentRemotePath))
        {
            return;
        }

        var currentDrive = FindBestMatchingDrive(CurrentRemotePath) ?? RemoteDrives.FirstOrDefault();
        if (currentDrive != null &&
            string.Equals(CurrentRemotePath, currentDrive.MountPoint, StringComparison.Ordinal))
        {
            // Never escape above the external drive root into Linux system "/"
            return;
        }

        var parent = SftpTransferService.GetParentRemotePath(CurrentRemotePath);
        if (currentDrive != null &&
            !parent.Equals(currentDrive.MountPoint, StringComparison.Ordinal) &&
            !parent.StartsWith(currentDrive.MountPoint + "/", StringComparison.Ordinal))
        {
            await LoadDirectoryAsync(currentDrive.MountPoint);
            return;
        }

        if (!string.Equals(parent, CurrentRemotePath, StringComparison.Ordinal))
        {
            await LoadDirectoryAsync(parent);
        }
    }

    [RelayCommand]
    private async Task OpenRemoteItemAsync(RemoteFileItem? item)
    {
        if (item == null) return;
        if (item.IsDirectory)
        {
            SearchQuery = string.Empty;
            await LoadDirectoryAsync(item.FullPath);
        }
        else
        {
            RequestPreviewFile?.Invoke(item);
        }
    }

    [RelayCommand]
    private void PreviewItem(RemoteFileItem? item)
    {
        if (item == null || item.IsDirectory) return;
        RequestPreviewFile?.Invoke(item);
    }

    [RelayCommand]
    private async Task RefreshDirectoryAsync()
    {
        if (!_profile.IsConfigured) return;
        await RefreshDrivesAsync();
        if (!HasExternalDrives)
        {
            _allCurrentDirectoryItems.Clear();
            RemoteFiles.Clear();
            IsEmptyDirectory = true;
            EmptyDirectoryText = "未检测到已挂载的外接硬盘，请检查服务器挂载后点击刷新";
            return;
        }

        string target = string.IsNullOrWhiteSpace(CurrentRemotePath)
            ? RemoteDrives[0].MountPoint
            : CurrentRemotePath;
        await LoadDirectoryAsync(target);
    }

    [RelayCommand]
    private void ToggleNewFolderBar()
    {
        if (!HasExternalDrives || string.IsNullOrWhiteSpace(CurrentRemotePath))
        {
            ShowInlineNotice("未检测到可用外接硬盘");
            return;
        }
        IsCreatingFolder = !IsCreatingFolder;
        NewFolderName = string.Empty;
    }

    [RelayCommand]
    private void CancelNewFolder()
    {
        IsCreatingFolder = false;
        NewFolderName = string.Empty;
    }

    [RelayCommand]
    private async Task ConfirmCreateFolderAsync()
    {
        var name = NewFolderName?.Trim();
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.Contains('/') || name.Contains('\\'))
        {
            ShowInlineNotice("请输入合法的文件夹名称（不能包含斜杠或为 . / ..）");
            return;
        }
        if (string.IsNullOrWhiteSpace(CurrentRemotePath))
        {
            ShowInlineNotice("当前无可用的外接硬盘路径");
            return;
        }

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await _transferService.CreateDirectoryAsync(CurrentRemotePath, name, cts.Token);
            IsCreatingFolder = false;
            NewFolderName = string.Empty;
            await LoadDirectoryAsync(CurrentRemotePath);
        }
        catch (Exception ex)
        {
            ShowInlineNotice($"新建失败：{SimplifyError(ex)}");
        }
    }

    [RelayCommand]
    private async Task RequestDeleteItemAsync(RemoteFileItem? item)
    {
        if (item == null) return;

        if (!item.IsConfirmingDelete)
        {
            foreach (var other in RemoteFiles)
            {
                other.IsConfirmingDelete = false;
            }
            item.IsConfirmingDelete = true;
            int version = ++_deleteConfirmVersion;

            // Auto-reset confirmation state after 3.5s
            _ = Task.Run(async () =>
            {
                await Task.Delay(3500);
                Application.Current?.Dispatcher.InvokeAsync(() =>
                {
                    if (!_disposed && version == _deleteConfirmVersion)
                    {
                        item.IsConfirmingDelete = false;
                    }
                });
            });
            return;
        }

        item.IsConfirmingDelete = false;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await _transferService.DeleteItemAsync(item, cts.Token);
            await LoadDirectoryAsync(CurrentRemotePath);
        }
        catch (Exception ex)
        {
            ShowInlineNotice($"删除失败：{SimplifyError(ex)}");
        }
    }

    [RelayCommand]
    private async Task PickAndUploadFilesAsync()
    {
        if (!_profile.IsConfigured)
        {
            OpenConfig();
            return;
        }

        string[]? selectedFiles = null;
        using (BeginDialogGuard?.Invoke())
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择要上传到服务器的本地文件",
                Multiselect = true
            };

            if (dialog.ShowDialog() == true && dialog.FileNames.Length > 0)
            {
                selectedFiles = dialog.FileNames;
            }
        }

        if (selectedFiles != null && selectedFiles.Length > 0)
        {
            await EnqueueUploadAsync(selectedFiles);
        }
    }

    [RelayCommand]
    private async Task DownloadItemAsync(RemoteFileItem? item)
    {
        if (item == null || item.IsDirectory || !_profile.IsConfigured)
        {
            return;
        }

        string targetDir = string.IsNullOrWhiteSpace(_profile.DefaultLocalDownloadPath)
            ? ServerProfile.GetSystemDownloadsPath()
            : _profile.DefaultLocalDownloadPath;

        string folderLabel = Path.GetFileName(targetDir.TrimEnd('\\', '/'));
        if (string.IsNullOrEmpty(folderLabel)) folderLabel = targetDir;

        await RunTransferAsync(
            isUpload: false,
            async (progress, ct) =>
            {
                await _transferService.DownloadFileAsync(item, targetDir, progress, ct);
            },
            refreshRemoteOnComplete: false,
            completedMessage: $"已下载到 {folderLabel}");
    }

    public async Task EnqueueUploadAsync(string[] localPaths)
    {
        if (localPaths.Length == 0) return;

        if (!_profile.IsConfigured)
        {
            OpenConfig();
            ShowConfigStatus("请先配置并连接 Linux 服务器后再上传文件。", isError: true);
            return;
        }

        if (!_hasLoadedInitialDirectory)
        {
            await LoadInitialDirectoryAsync();
        }

        if (!HasExternalDrives)
        {
            ShowInlineNotice("未检测到已挂载的外接硬盘，无法上传");
            return;
        }

        var activeDrive = FindBestMatchingDrive(CurrentRemotePath) ?? RemoteDrives[0];
        if (string.IsNullOrWhiteSpace(CurrentRemotePath) ||
            (!CurrentRemotePath.Equals(activeDrive.MountPoint, StringComparison.Ordinal) &&
             !CurrentRemotePath.StartsWith(activeDrive.MountPoint + "/", StringComparison.Ordinal)))
        {
            CurrentRemotePath = activeDrive.MountPoint;
            UpdateActiveDriveHighlight(activeDrive);
            RebuildBreadcrumbs(CurrentRemotePath);
        }

        string targetRemoteDir = CurrentRemotePath;
        await RunTransferAsync(
            isUpload: true,
            async (progress, ct) =>
            {
                await _transferService.UploadPathsAsync(localPaths, targetRemoteDir, progress, ct);
            },
            refreshRemoteOnComplete: true,
            completedMessage: "传输完成");
    }

    private async Task RunTransferAsync(
        bool isUpload,
        Func<IProgress<TransferProgressInfo>, CancellationToken, Task> work,
        bool refreshRemoteOnComplete,
        string completedMessage)
    {
        await _transferQueueLock.WaitAsync();
        try
        {
            _hideTransferCts?.Cancel();
            _transferCts?.Dispose();
            _transferCts = new CancellationTokenSource();
            var ct = _transferCts.Token;

            var progress = new Progress<TransferProgressInfo>(info =>
            {
                _mainViewModel.UpdateTransferDrawer(
                    visible: true,
                    active: true,
                    isUpload: info.IsUpload,
                    title: info.TitleText,
                    speed: info.SpeedText,
                    percent: info.Percent);
            });

            try
            {
                await work(progress, ct);

                _mainViewModel.UpdateTransferDrawer(
                    visible: true,
                    active: false,
                    isUpload: isUpload,
                    title: completedMessage,
                    speed: string.Empty,
                    percent: 100);

                if (refreshRemoteOnComplete && HasExternalDrives && !string.IsNullOrWhiteSpace(CurrentRemotePath))
                {
                    await LoadDirectoryAsync(CurrentRemotePath);
                }

                ScheduleHideTransferDrawer(TimeSpan.FromMilliseconds(1800));
            }
            catch (OperationCanceledException)
            {
                _mainViewModel.UpdateTransferDrawer(
                    visible: true,
                    active: false,
                    isUpload: isUpload,
                    title: "已取消传输",
                    speed: string.Empty,
                    percent: 0);
                ScheduleHideTransferDrawer(TimeSpan.FromMilliseconds(1200));
            }
            catch (Exception ex)
            {
                _mainViewModel.UpdateTransferDrawer(
                    visible: true,
                    active: false,
                    isUpload: isUpload,
                    title: $"传输失败：{SimplifyError(ex)}",
                    speed: string.Empty,
                    percent: 0);
                ScheduleHideTransferDrawer(TimeSpan.FromMilliseconds(3000));
            }
        }
        finally
        {
            _transferQueueLock.Release();
        }
    }

    private void CancelCurrentTransfer()
    {
        try
        {
            _transferCts?.Cancel();
        }
        catch
        {
            // Ignore cancellation race
        }
    }

    private void ScheduleHideTransferDrawer(TimeSpan delay)
    {
        if (_disposed) return;
        _hideTransferCts?.Cancel();
        _hideTransferCts?.Dispose();
        _hideTransferCts = new CancellationTokenSource();
        var token = _hideTransferCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delay, token);
                if (!token.IsCancellationRequested && !_disposed)
                {
                    Application.Current?.Dispatcher.InvokeAsync(() =>
                    {
                        if (!_disposed && !_mainViewModel.IsTransferActive)
                        {
                            _mainViewModel.UpdateTransferDrawer(false, false, true, string.Empty, string.Empty, 0);
                        }
                    });
                }
            }
            catch (OperationCanceledException)
            {
                // Newer transfer superseded hide timer
            }
        }, token);
    }

    private async Task PollMonitorTickAsync()
    {
        if (_isMonitorSampling || !_profile.IsConfigured || IsConfigMode)
        {
            return;
        }

        _isMonitorSampling = true;
        if (!IsOnline)
        {
            IsConnecting = true;
            IsOfflineError = false;
            _mainViewModel.UpdateServerStatusBar($"{_profile.DisplayName} · 连接中...", _mainViewModel.StatusMetricsText, false, true, false);
        }

        var cancelCts = new CancellationTokenSource();
        _monitorCts?.Cancel();
        _monitorCts?.Dispose();
        _monitorCts = cancelCts;

        // 20s exceeds SshConnectionService ConnectTimeout (10s) + CommandTimeout (8s)
        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancelCts.Token, timeoutCts.Token);
        var externalToken = cancelCts.Token;
        var timeoutToken = timeoutCts.Token;

        try
        {
            var metrics = await _monitorService.SampleAsync(linkedCts.Token);
            if (_disposed || !_isMonitorPollingAllowed || IsConfigMode) return;

            IsOnline = true;
            IsConnecting = false;
            IsOfflineError = false;
            HasConnectionError = false;
            ConnectionErrorBanner = string.Empty;

            ServerAliasDisplay = _profile.DisplayName;
            LatencyText = $"{metrics.LatencyMs}ms";
            UptimeText = metrics.UptimeText;

            CpuPercent = metrics.CpuPercent;
            CpuPercentText = $"{metrics.CpuPercent:0}%";
            CpuCoresText = $"{metrics.CpuCores} 核";

            MemPercent = metrics.MemPercent;
            MemPercentText = $"{metrics.MemPercent:0}%";
            MemDetailText = $"{metrics.MemUsedGb:0.0} / {metrics.MemTotalGb:0.0} G";

            var activeExt = FindBestMatchingDrive(CurrentRemotePath) ?? RemoteDrives.FirstOrDefault();
            if (activeExt != null && activeExt.TotalBytes > 0)
            {
                DiskCardTitle = "外接硬盘";
                DiskPercent = activeExt.UsagePercent;
                DiskPercentText = $"{activeExt.UsagePercent:0}%";
                double usedGb = activeExt.UsedBytes / (1024.0 * 1024.0 * 1024.0);
                double totalGb = activeExt.TotalBytes / (1024.0 * 1024.0 * 1024.0);
                DiskDetailText = totalGb >= 1000
                    ? $"{usedGb / 1024.0:0.0} / {totalGb / 1024.0:0.0} T"
                    : $"{usedGb:0.0} / {totalGb:0.0} G";
            }
            else
            {
                DiskCardTitle = "磁盘 /";
                DiskPercent = metrics.DiskPercent;
                DiskPercentText = $"{metrics.DiskPercent:0}%";
                DiskDetailText = $"{metrics.DiskUsedGb:0.0} / {metrics.DiskTotalGb:0.0} G";
            }

            LoadText = $"系统负载 {metrics.LoadAvg1m:0.00}";
            NetSpeedText = $"↑ {metrics.NetTxText}  ↓ {metrics.NetRxText}";

            _mainViewModel.UpdateServerStatusBar(
                $"{_profile.DisplayName} · {metrics.LatencyMs}ms",
                $"CPU {metrics.CpuPercent:0}% · 内存 {metrics.MemPercent:0}%",
                isOnline: true,
                isConnecting: false,
                isOfflineError: false);
        }
        catch (OperationCanceledException)
        {
            if (externalToken.IsCancellationRequested || _disposed || !_isMonitorPollingAllowed || IsConfigMode)
            {
                IsConnecting = false;
                if (!_disposed && !IsOnline && !IsOfflineError)
                {
                    _mainViewModel.UpdateServerStatusBar(
                        $"{_profile.DisplayName} · 未连接",
                        _mainViewModel.StatusMetricsText,
                        isOnline: false,
                        isConnecting: false,
                        isOfflineError: false);
                }
                return;
            }

            if (timeoutToken.IsCancellationRequested || _isMonitorPollingAllowed)
            {
                ApplyMonitorFailureState("连接超时：服务器响应过慢或网络不可达", "连接超时", "超时");
            }
        }
        catch (Exception ex)
        {
            if (_disposed || !_isMonitorPollingAllowed || IsConfigMode) return;
            ApplyMonitorFailureState($"连接断开：{SimplifyError(ex)}", "已断开", "断开");
        }
        finally
        {
            _isMonitorSampling = false;
        }
    }

    private void ApplyMonitorFailureState(string bannerText, string statusSuffix, string latencyLabel)
    {
        IsOnline = false;
        IsConnecting = false;
        IsOfflineError = true;
        HasConnectionError = true;
        ConnectionErrorBanner = bannerText;
        LatencyText = latencyLabel;

        _mainViewModel.UpdateServerStatusBar(
            $"{_profile.DisplayName} · {statusSuffix}",
            _mainViewModel.StatusMetricsText,
            isOnline: false,
            isConnecting: false,
            isOfflineError: true);
    }

    private async Task RefreshDrivesAsync()
    {
        if (!_profile.IsConfigured) return;

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var drives = await _transferService.DiscoverDrivesAsync(cts.Token);

            RemoteDrives.Clear();
            foreach (var d in drives)
            {
                RemoteDrives.Add(d);
            }

            HasExternalDrives = RemoteDrives.Count > 0;
            HasMultipleDrives = RemoteDrives.Count > 1;
            var activeDrive = FindBestMatchingDrive(CurrentRemotePath) ?? RemoteDrives.FirstOrDefault();
            UpdateActiveDriveHighlight(activeDrive);
            UpdateDriveSummary(activeDrive);
        }
        catch
        {
            // Keep existing drives if transient refresh fails
        }
    }

    private void UpdateDriveSummary(RemoteDriveItem? drive)
    {
        if (drive == null)
        {
            CurrentDriveSummaryText = "未检测到外接硬盘";
            CurrentDriveUsagePercent = 0;
            return;
        }

        CurrentDriveUsagePercent = drive.UsagePercent;
        CurrentDriveSummaryText = $"{drive.DisplayName} · {drive.ShortCapacityText}";

        if (drive.TotalBytes > 0)
        {
            DiskCardTitle = "外接硬盘";
            DiskPercent = drive.UsagePercent;
            DiskPercentText = $"{drive.UsagePercent:0}%";
            double usedGb = drive.UsedBytes / (1024.0 * 1024.0 * 1024.0);
            double totalGb = drive.TotalBytes / (1024.0 * 1024.0 * 1024.0);
            DiskDetailText = totalGb >= 1000
                ? $"{usedGb / 1024.0:0.0} / {totalGb / 1024.0:0.0} T"
                : $"{usedGb:0.0} / {totalGb:0.0} G";
        }
    }

    private async Task LoadInitialDirectoryAsync()
    {
        if (!_profile.IsConfigured || _isLoadingInitialDirectory || _disposed) return;
        _isLoadingInitialDirectory = true;

        try
        {
            IsLoadingDirectory = true;
            await RefreshDrivesAsync();

            if (!HasExternalDrives)
            {
                _hasLoadedInitialDirectory = true;
                IsLoadingDirectory = false;
                CurrentRemotePath = string.Empty;
                _allCurrentDirectoryItems.Clear();
                RemoteFiles.Clear();
                RebuildBreadcrumbs(string.Empty);
                IsEmptyDirectory = true;
                EmptyDirectoryText = "未检测到已挂载的外接硬盘，请检查服务器挂载后点击刷新";
                return;
            }

            string targetPath = RemoteDrives[0].MountPoint;
            if (!string.IsNullOrWhiteSpace(_profile.DefaultRemotePath))
            {
                string preferred = SftpTransferService.NormalizeRemotePath(_profile.DefaultRemotePath);
                var matchedDrive = FindBestMatchingDrive(preferred);
                if (matchedDrive != null)
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    targetPath = await _transferService.ResolveWorkingDirectoryAsync(preferred, cts.Token);
                }
            }

            _hasLoadedInitialDirectory = true;
            await LoadDirectoryAsync(targetPath);
        }
        catch (Exception ex)
        {
            IsLoadingDirectory = false;
            IsEmptyDirectory = RemoteFiles.Count == 0;
            EmptyDirectoryText = $"无法读取网盘：{SimplifyError(ex)}";
        }
        finally
        {
            _isLoadingInitialDirectory = false;
        }
    }

    private async Task LoadDirectoryAsync(string remotePath)
    {
        if (!_profile.IsConfigured || _disposed || string.IsNullOrWhiteSpace(remotePath)) return;

        int version = ++_dirLoadVersion;
        IsLoadingDirectory = true;
        IsCreatingFolder = false;
        string normalized = SftpTransferService.NormalizeRemotePath(remotePath);

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var entries = await _transferService.ListDirectoryAsync(normalized, cts.Token);
            if (_disposed || version != _dirLoadVersion) return;

            CurrentRemotePath = normalized;
            RebuildBreadcrumbs(normalized);

            _allCurrentDirectoryItems.Clear();
            _allCurrentDirectoryItems.AddRange(entries);
            ApplySearchFilter();
        }
        catch (Exception ex)
        {
            if (_disposed || version != _dirLoadVersion) return;
            ShowInlineNotice($"加载目录失败：{SimplifyError(ex)}");
            IsEmptyDirectory = RemoteFiles.Count == 0;
            if (IsEmptyDirectory)
            {
                EmptyDirectoryText = $"无法读取目录：{SimplifyError(ex)}";
            }
        }
        finally
        {
            if (version == _dirLoadVersion)
            {
                IsLoadingDirectory = false;
            }
        }
    }

    private void ApplySearchFilter()
    {
        string query = SearchQuery?.Trim() ?? string.Empty;
        IEnumerable<RemoteFileItem> source = string.IsNullOrEmpty(query)
            ? _allCurrentDirectoryItems
            : _allCurrentDirectoryItems.Where(x => x.Name.Contains(query, StringComparison.OrdinalIgnoreCase));

        RemoteFiles.Clear();
        foreach (var entry in source)
        {
            RemoteFiles.Add(entry);
        }

        IsEmptyDirectory = RemoteFiles.Count == 0;
        EmptyDirectoryText = !HasExternalDrives
            ? "未检测到已挂载的外接硬盘，请检查服务器挂载后点击刷新"
            : string.IsNullOrEmpty(query)
                ? "当前目录为空，可拖入文件直接上传"
                : $"未找到包含 “{query}” 的文件";
    }

    private RemoteDriveItem? FindBestMatchingDrive(string remotePath)
    {
        string norm = SftpTransferService.NormalizeRemotePath(remotePath);
        RemoteDriveItem? best = null;

        foreach (var drive in RemoteDrives)
        {
            string mp = drive.MountPoint;
            bool matches = mp == "/"
                ? norm.StartsWith('/')
                : norm.Equals(mp, StringComparison.Ordinal) || norm.StartsWith(mp + "/", StringComparison.Ordinal);

            if (matches && (best == null || mp.Length > best.MountPoint.Length))
            {
                best = drive;
            }
        }

        return best;
    }

    private void UpdateActiveDriveHighlight(RemoteDriveItem? activeDrive)
    {
        foreach (var d in RemoteDrives)
        {
            d.IsActiveDrive = activeDrive != null && string.Equals(d.MountPoint, activeDrive.MountPoint, StringComparison.Ordinal);
        }
    }

    private void RebuildBreadcrumbs(string remotePath)
    {
        Breadcrumbs.Clear();

        if (!HasExternalDrives || string.IsNullOrWhiteSpace(remotePath))
        {
            Breadcrumbs.Add(new BreadcrumbSegment { Label = "个人网盘", FullPath = string.Empty, IsCloudRoot = true, IsLast = true });
            return;
        }

        string norm = SftpTransferService.NormalizeRemotePath(remotePath);
        var drive = FindBestMatchingDrive(norm) ?? RemoteDrives[0];
        UpdateActiveDriveHighlight(drive);
        UpdateDriveSummary(drive);

        string relative = norm.Length > drive.MountPoint.Length &&
                          norm.StartsWith(drive.MountPoint + "/", StringComparison.Ordinal)
            ? norm[(drive.MountPoint.Length + 1)..]
            : string.Empty;

        var subParts = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var fullList = new List<BreadcrumbSegment>
        {
            new()
            {
                Label = "个人网盘",
                FullPath = drive.MountPoint,
                IsCloudRoot = true,
                IsLast = subParts.Length == 0
            }
        };

        string acc = drive.MountPoint;
        for (int i = 0; i < subParts.Length; i++)
        {
            acc += "/" + subParts[i];
            fullList.Add(new BreadcrumbSegment
            {
                Label = subParts[i],
                FullPath = acc,
                IsLast = i == subParts.Length - 1
            });
        }

        // Keep "个人网盘" on the left and fold deep middle folders
        if (fullList.Count > 4)
        {
            Breadcrumbs.Add(fullList[0]);
            Breadcrumbs.Add(new BreadcrumbSegment { Label = "…", FullPath = drive.MountPoint, IsLast = false });
            Breadcrumbs.Add(fullList[^2]);
            Breadcrumbs.Add(fullList[^1]);
        }
        else
        {
            foreach (var seg in fullList)
            {
                Breadcrumbs.Add(seg);
            }
        }
    }

    private void LoadFormFromProfile()
    {
        EditAlias = _profile.Alias;
        EditHost = _profile.Host;
        EditPortText = _profile.Port.ToString();
        EditUsername = _profile.Username;
        EditAuthType = _profile.AuthType;
        EditPrivateKeyPath = _profile.PrivateKeyPath;
        EditRemotePath = _profile.DefaultRemotePath;
        EditLocalDownloadPath = string.IsNullOrWhiteSpace(_profile.DefaultLocalDownloadPath)
            ? ServerProfile.GetSystemDownloadsPath()
            : _profile.DefaultLocalDownloadPath;
        HasSavedPassword = !string.IsNullOrEmpty(_profile.EncryptedPassword);
        HasSavedPassphrase = !string.IsNullOrEmpty(_profile.EncryptedPassphrase);
        ClearSecretBoxes?.Invoke();
    }

    private bool TryBuildDraftProfile(
        string? plainPasswordInput,
        string? plainPassphraseInput,
        out ServerProfile draft,
        out string plainPassword,
        out string plainPassphrase,
        out string error)
    {
        draft = new ServerProfile();
        plainPassword = plainPasswordInput ?? string.Empty;
        plainPassphrase = plainPassphraseInput ?? string.Empty;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(EditHost))
        {
            error = "请填写服务器地址（公网域名 / FRP 地址 / IP）。";
            return false;
        }

        if (!int.TryParse(EditPortText?.Trim(), out int port) || port <= 0 || port > 65535)
        {
            error = "请输入有效的 SSH 端口号（1–65535）。";
            return false;
        }

        if (string.IsNullOrWhiteSpace(EditUsername))
        {
            error = "请填写 SSH 登录用户名。";
            return false;
        }

        if (EditAuthType == ServerAuthType.PrivateKey)
        {
            if (string.IsNullOrWhiteSpace(EditPrivateKeyPath) || !File.Exists(EditPrivateKeyPath.Trim()))
            {
                error = "请选择存在的 SSH 私钥文件（如 id_ed25519 / id_rsa / .pem）。";
                return false;
            }
        }
        else
        {
            if (string.IsNullOrEmpty(plainPassword) && (_isAddingNewServer || string.IsNullOrEmpty(_profile.EncryptedPassword)))
            {
                error = "请输入 SSH 登录密码。";
                return false;
            }
        }

        draft = new ServerProfile
        {
            Id = _isAddingNewServer ? Guid.NewGuid().ToString("N") : _profile.Id,
            Alias = string.IsNullOrWhiteSpace(EditAlias) ? EditHost.Trim() : EditAlias.Trim(),
            Host = EditHost.Trim(),
            Port = port,
            Username = EditUsername.Trim(),
            AuthType = EditAuthType,
            PrivateKeyPath = EditPrivateKeyPath?.Trim() ?? string.Empty,
            EncryptedPassword = _isAddingNewServer ? string.Empty : _profile.EncryptedPassword,
            EncryptedPassphrase = _isAddingNewServer ? string.Empty : _profile.EncryptedPassphrase,
            DefaultRemotePath = string.IsNullOrWhiteSpace(EditRemotePath) ? string.Empty : EditRemotePath.Trim(),
            DefaultLocalDownloadPath = string.IsNullOrWhiteSpace(EditLocalDownloadPath)
                ? ServerProfile.GetSystemDownloadsPath()
                : EditLocalDownloadPath.Trim()
        };

        return true;
    }

    [RelayCommand]
    public async Task DisconnectAsync()
    {
        _isMonitorPollingAllowed = false;
        _monitorTimer.Stop();
        CancelCurrentTransfer();
        await _sshService.DisconnectAllAsync();
        IsOnline = false;
        IsConnecting = false;
        IsOfflineError = false;
        ShowConfigStatus("已断开 SSH 连接", isError: false);
        _mainViewModel.UpdateServerStatusBar(_profile.IsConfigured ? $"{_profile.DisplayName} · 已断开" : "未配置服务器", "点击连接", false, false, false);
    }

    [RelayCommand]
    public async Task ClearServerConfigAsync()
    {
        await DisconnectAsync();
        _isAddingNewServer = false;
        _store = _profileStorage.DeleteProfile(_profile.Id);
        var next = _store.Profiles.FirstOrDefault(p => p.IsConfigured);

        if (next != null)
        {
            _profile = next;
            _store = _profileStorage.SetActiveProfile(_profile.Id);
            _sshService.SetActiveProfile(_profile);
            _monitorService.ResetBaselines();
            RebuildServerSlots();
            LoadFormFromProfile();
            ResetRuntimeViewState();
            ServerAliasDisplay = _profile.DisplayName;
            CanCancelConfig = true;
            IsConfigMode = false;
            _hasLoadedInitialDirectory = false;
            CurrentRemotePath = string.IsNullOrWhiteSpace(_profile.DefaultRemotePath)
                ? string.Empty
                : SftpTransferService.NormalizeRemotePath(_profile.DefaultRemotePath);
            RebuildBreadcrumbs(CurrentRemotePath);
            SetMonitoringActive(_mainViewModel.IsDrawerOpen && _mainViewModel.IsServerTabActive);
            ShowConfigStatus("已删除该服务器并切换到另一台服务器", isError: false);
            return;
        }

        _profile = new ServerProfile();
        _sshService.SetActiveProfile(_profile);
        _monitorService.ResetBaselines();
        RebuildServerSlots();
        LoadFormFromProfile();
        ResetRuntimeViewState();
        ServerAliasDisplay = "未配置服务器";
        CanCancelConfig = false;
        CanDeleteEditingServer = false;
        ConfigHeaderTitle = "服务器连接设置";
        IsConfigMode = true;
        _hasLoadedInitialDirectory = false;
        ShowConfigStatus("已清除服务器配置", isError: false);
    }

    private void ShowConfigStatus(string message, bool isError)
    {
        ConfigStatusMessage = message;
        IsConfigStatusError = isError;
        HasConfigStatusMessage = !string.IsNullOrWhiteSpace(message);
    }

    private void ShowInlineNotice(string message)
    {
        int version = ++_inlineNoticeVersion;
        InlineNoticeText = message;
        HasInlineNotice = true;

        _ = Task.Run(async () =>
        {
            await Task.Delay(3500);
            Application.Current?.Dispatcher.InvokeAsync(() =>
            {
                if (!_disposed && version == _inlineNoticeVersion)
                {
                    HasInlineNotice = false;
                }
            });
        });
    }

    private static string SimplifyError(Exception ex)
    {
        var msg = ex.Message?.Trim();
        if (string.IsNullOrEmpty(msg)) return ex.GetType().Name;
        return msg.Length > 80 ? msg[..80] + "…" : msg;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _monitorTimer.Stop();
        _mainViewModel.RequestCancelTransfer -= CancelCurrentTransfer;
        _mainViewModel.RequestRefreshServerFromStatusBar -= OnRefreshServerFromStatusBar;
        _monitorCts?.Cancel();
        _monitorCts?.Dispose();
        _monitorCts = null;
        _transferCts?.Cancel();
        _transferCts?.Dispose();
        _transferCts = null;
        _hideTransferCts?.Cancel();
        _hideTransferCts?.Dispose();
        _hideTransferCts = null;
    }
}
