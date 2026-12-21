using CommunityToolkit.Mvvm.ComponentModel;
using MicaDesk.Helpers;

namespace MicaDesk.Models;

public sealed partial class RemoteDriveItem : ObservableObject
{
    public string Device { get; init; } = string.Empty;

    public string FileSystem { get; init; } = string.Empty;

    public string MountPoint { get; init; } = "/";

    public string DisplayName { get; init; } = "系统盘";

    public bool IsExternalOrDataDrive { get; init; }

    public long TotalBytes { get; init; }

    public long UsedBytes { get; init; }

    public long AvailableBytes { get; init; }

    public double UsagePercent => TotalBytes > 0
        ? Math.Clamp((double)UsedBytes / TotalBytes * 100.0, 0, 100)
        : 0;

    public string CapacitySummaryText =>
        $"可用 {FormatHelper.FormatBytes(AvailableBytes)}，共 {FormatHelper.FormatBytes(TotalBytes)}";

    public string ShortCapacityText =>
        $"{FormatHelper.FormatBytes(UsedBytes)} / {FormatHelper.FormatBytes(TotalBytes)}";

    [ObservableProperty]
    private bool _isActiveDrive;
}
