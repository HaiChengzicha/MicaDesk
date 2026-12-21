namespace MicaDesk.Models;

public enum CourseWeekType
{
    All = 0,
    Odd = 1,
    Even = 2
}

public sealed class PeriodSlot
{
    public int Index { get; set; }
    public string StartTime { get; set; } = "08:00";
    public string EndTime { get; set; } = "08:45";
}

public sealed class CourseEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string Location { get; set; } = string.Empty;
    public string Teacher { get; set; } = string.Empty;
    public int DayOfWeek { get; set; } = 1; // 1=Mon .. 7=Sun
    public int StartPeriod { get; set; } = 1;
    public int EndPeriod { get; set; } = 2;
    public int StartWeek { get; set; } = 1;
    public int EndWeek { get; set; } = 16;
    public CourseWeekType WeekType { get; set; } = CourseWeekType.All;
    public string ColorHex { get; set; } = "#52C5FF";
    public string CustomStartTime { get; set; } = string.Empty;
    public string CustomEndTime { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;

    public bool OccursInWeek(int week)
    {
        if (week < StartWeek || week > EndWeek) return false;
        return WeekType switch
        {
            CourseWeekType.Odd => week % 2 == 1,
            CourseWeekType.Even => week % 2 == 0,
            _ => true
        };
    }

    public CourseEntry Clone() => new()
    {
        Id = Id,
        Name = Name,
        Location = Location,
        Teacher = Teacher,
        DayOfWeek = DayOfWeek,
        StartPeriod = StartPeriod,
        EndPeriod = EndPeriod,
        StartWeek = StartWeek,
        EndWeek = EndWeek,
        WeekType = WeekType,
        ColorHex = ColorHex,
        CustomStartTime = CustomStartTime,
        CustomEndTime = CustomEndTime,
        Notes = Notes
    };
}

public sealed class CourseScheduleData
{
    public string SemesterName { get; set; } = "新学期";
    public DateOnly SemesterStartDate { get; set; } = GetDefaultSemesterStartMonday();
    public int TotalWeeks { get; set; } = 18;
    public bool SkipLegalHolidays { get; set; } = true;
    public List<PeriodSlot> PeriodSlots { get; set; } = CreateDefaultPeriodSlots();
    public List<CourseEntry> Courses { get; set; } = [];

    public static DateOnly GetDefaultSemesterStartMonday()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        int offset = ((int)today.DayOfWeek + 6) % 7;
        return today.AddDays(-offset);
    }

    public static List<PeriodSlot> CreateDefaultPeriodSlots() =>
    [
        new() { Index = 1, StartTime = "08:00", EndTime = "08:45" },
        new() { Index = 2, StartTime = "08:55", EndTime = "09:40" },
        new() { Index = 3, StartTime = "10:00", EndTime = "10:45" },
        new() { Index = 4, StartTime = "10:55", EndTime = "11:40" },
        new() { Index = 5, StartTime = "14:00", EndTime = "14:45" },
        new() { Index = 6, StartTime = "14:55", EndTime = "15:40" },
        new() { Index = 7, StartTime = "16:00", EndTime = "16:45" },
        new() { Index = 8, StartTime = "16:55", EndTime = "17:40" },
        new() { Index = 9, StartTime = "19:00", EndTime = "19:45" },
        new() { Index = 10, StartTime = "19:55", EndTime = "20:40" },
        new() { Index = 11, StartTime = "20:50", EndTime = "21:35" },
        new() { Index = 12, StartTime = "21:40", EndTime = "22:25" }
    ];

    public void EnsureDefaults()
    {
        if (string.IsNullOrWhiteSpace(SemesterName))
        {
            SemesterName = "新学期";
        }
        TotalWeeks = Math.Clamp(TotalWeeks, 1, 30);
        if (PeriodSlots == null || PeriodSlots.Count == 0)
        {
            PeriodSlots = CreateDefaultPeriodSlots();
        }
        Courses ??= [];
    }

    public CourseScheduleData Clone() => new()
    {
        SemesterName = SemesterName,
        SemesterStartDate = SemesterStartDate,
        TotalWeeks = TotalWeeks,
        SkipLegalHolidays = SkipLegalHolidays,
        PeriodSlots = PeriodSlots.Select(p => new PeriodSlot
        {
            Index = p.Index,
            StartTime = p.StartTime,
            EndTime = p.EndTime
        }).ToList(),
        Courses = Courses.Select(c => c.Clone()).ToList()
    };
}
