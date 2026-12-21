using System.Text.Json.Serialization;

namespace MicaDesk.Models;

public sealed class ScheduleSubTask
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Title { get; set; } = string.Empty;

    public bool Done { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

public sealed class ScheduleItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Title { get; set; } = string.Empty;

    public DateOnly Date { get; set; } = DateOnly.FromDateTime(DateTime.Today);

    /// <summary>
    /// Optional time of day ("HH:mm"). Null represents an all-day item.
    /// </summary>
    public TimeOnly? Time { get; set; }

    public bool IsDdl { get; set; }

    public bool Done { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public List<ScheduleSubTask> SubTasks { get; set; } = [];

    // Reserved for Stage 3 Windows Toast tiered reminders
    public bool NotifiedOneDay { get; set; }

    public bool NotifiedOneHour { get; set; }

    public DateTime? SnoozeUntil { get; set; }

    [JsonIgnore]
    public DateTime EffectiveDeadline =>
        Date.ToDateTime(Time ?? new TimeOnly(9, 0));
}
