namespace MicaDesk.Models;

public sealed class SpecialDateItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Title { get; set; } = string.Empty;

    public int Month { get; set; } = 1;

    public int Day { get; set; } = 1;

    /// <summary>
    /// Optional year for one-time special dates or record origin year.
    /// </summary>
    public int? Year { get; set; }

    public bool RepeatYearly { get; set; } = true;

    public string Category { get; set; } = "纪念日";

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public DateOnly? GetNextOccurrence(DateOnly today)
    {
        int month = Math.Clamp(Month, 1, 12);
        int day = Math.Clamp(Day, 1, 31);

        if (!RepeatYearly)
        {
            int targetYear = Math.Clamp(Year ?? today.Year, 1, 9999);
            int safeDay = Math.Min(day, DateTime.DaysInMonth(targetYear, month));
            var exact = new DateOnly(targetYear, month, safeDay);
            return exact >= today ? exact : null;
        }

        int thisYearDay = Math.Min(day, DateTime.DaysInMonth(today.Year, month));
        var candidate = new DateOnly(today.Year, month, thisYearDay);
        if (candidate >= today)
        {
            return candidate;
        }

        if (today.Year >= 9999) return null;
        int nextYear = today.Year + 1;
        int nextYearDay = Math.Min(day, DateTime.DaysInMonth(nextYear, month));
        return new DateOnly(nextYear, month, nextYearDay);
    }
}
