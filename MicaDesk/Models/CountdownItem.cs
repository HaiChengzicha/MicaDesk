namespace MicaDesk.Models;

public sealed class CountdownItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Title { get; set; } = string.Empty;

    public DateTime TargetDateTime { get; set; }

    public bool HasSpecificTime { get; set; }

    public bool IsCountUp { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.Now;
}
