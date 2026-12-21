namespace MicaDesk.Models;

public sealed class TransferProgressInfo
{
    public bool IsActive { get; init; }
    public bool IsCompleted { get; init; }
    public bool IsFailed { get; init; }
    public bool IsUpload { get; init; }
    public string TitleText { get; init; } = string.Empty;
    public string SpeedText { get; init; } = string.Empty;
    public double Percent { get; init; }
    public string PercentText => $"{Math.Clamp(Percent, 0, 100):0}%";
}
