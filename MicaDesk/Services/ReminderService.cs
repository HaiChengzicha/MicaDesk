using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Toolkit.Uwp.Notifications;
using MicaDesk.Models;
using MicaDesk.ViewModels;

namespace MicaDesk.Services;

public sealed class ReminderService : IDisposable
{
    private const string ArgAction = "action";
    private const string ArgScheduleId = "scheduleId";
    private const string ActionComplete = "complete";
    private const string ActionSnooze = "snooze";

    private static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SnoozeDuration = TimeSpan.FromMinutes(15);

    private readonly ScheduleViewModel _scheduleViewModel;
    private readonly DispatcherTimer _scanTimer;
    private bool _isStarted;
    private bool _isDisposed;

    public event Action? RequestOpenScheduleTab;

    public ReminderService(ScheduleViewModel scheduleViewModel)
    {
        _scheduleViewModel = scheduleViewModel;

        _scanTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = ScanInterval
        };
        _scanTimer.Tick += (_, _) => ScanAndNotify();
    }

    public void Start()
    {
        if (_isStarted || _isDisposed)
        {
            return;
        }

        _isStarted = true;
        ToastNotificationManagerCompat.OnActivated += OnToastActivated;
        _scheduleViewModel.SchedulesMutated += OnSchedulesMutated;

        _scanTimer.Start();
        ScanAndNotify();
    }

    private void OnSchedulesMutated()
    {
        ScanAndNotify();
    }

    public void ScanAndNotify()
    {
        if (_isDisposed)
        {
            return;
        }

        var now = DateTime.Now;
        var items = _scheduleViewModel.GetAllItemsSnapshot();
        bool anyFlagChanged = false;

        foreach (var item in items)
        {
            if (item.Done || !item.IsDdl)
            {
                continue;
            }

            var deadline = item.EffectiveDeadline;
            var remaining = deadline - now;

            // 1. Check active snooze reminder first
            if (item.SnoozeUntil.HasValue)
            {
                if (now >= item.SnoozeUntil.Value)
                {
                    item.SnoozeUntil = null;
                    anyFlagChanged = true;
                    ShowDdlToast(item, "稍后提醒", BuildDeadlineSubtitle(item, deadline));
                }
                continue;
            }

            // 2. Skip the 1-day tier if the item was created with less than 24h left
            if (!item.NotifiedOneDay && (deadline - item.CreatedAt) < TimeSpan.FromHours(24))
            {
                item.NotifiedOneDay = true;
                anyFlagChanged = true;
            }

            // 3. Tier 1: 1 day ahead (between 1h and 24h remaining)
            if (!item.NotifiedOneDay &&
                remaining <= TimeSpan.FromHours(24) &&
                remaining > TimeSpan.FromHours(1))
            {
                item.NotifiedOneDay = true;
                anyFlagChanged = true;
                ShowDdlToast(item, "DDL 提前 1 天提醒", BuildDeadlineSubtitle(item, deadline));
                continue;
            }

            // 4. Tier 2: 1 hour ahead (within 1h before deadline, small 5-minute grace window after)
            if (!item.NotifiedOneHour &&
                remaining <= TimeSpan.FromHours(1) &&
                remaining > TimeSpan.FromMinutes(-5))
            {
                item.NotifiedOneDay = true;
                item.NotifiedOneHour = true;
                anyFlagChanged = true;
                ShowDdlToast(item, "DDL 即将截止（1 小时内）", BuildDeadlineSubtitle(item, deadline));
            }
        }

        if (anyFlagChanged)
        {
            _scheduleViewModel.SaveExternalChanges();
        }
    }

    private static string BuildDeadlineSubtitle(ScheduleItem item, DateTime deadline)
    {
        string dateText = item.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string timeText = item.Time.HasValue
            ? item.Time.Value.ToString("HH:mm", CultureInfo.InvariantCulture)
            : "全天（按 09:00 提醒）";
        return $"截止：{dateText} {timeText}";
    }

    private static void ShowDdlToast(ScheduleItem item, string headerLabel, string subtitle)
    {
        try
        {
            new ToastContentBuilder()
                .AddArgument(ArgScheduleId, item.Id)
                .AddText(headerLabel)
                .AddText(item.Title)
                .AddText(subtitle)
                .AddButton(new ToastButton()
                    .SetContent("标记完成")
                    .AddArgument(ArgAction, ActionComplete)
                    .AddArgument(ArgScheduleId, item.Id)
                    .SetBackgroundActivation())
                .AddButton(new ToastButton()
                    .SetContent("稍后提醒 (15分)")
                    .AddArgument(ArgAction, ActionSnooze)
                    .AddArgument(ArgScheduleId, item.Id)
                    .SetBackgroundActivation())
                .Show(toast =>
                {
                    toast.Tag = item.Id.Length > 16 ? item.Id[..16] : item.Id;
                    toast.Group = "MicaDeskDDL";
                });
        }
        catch (Exception ex)
        {
            try
            {
                System.IO.Directory.CreateDirectory(AppSettings.AppDataDirectory);
                System.IO.File.AppendAllText(
                    System.IO.Path.Combine(AppSettings.AppDataDirectory, "error.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] Toast error: {ex}\n\n");
            }
            catch
            {
                // Ignore logging errors
            }
        }
    }

    private void OnToastActivated(ToastNotificationActivatedEventArgsCompat e)
    {
        ToastArguments args;
        try
        {
            args = ToastArguments.Parse(e.Argument);
        }
        catch
        {
            return;
        }

        args.TryGetValue(ArgAction, out string? action);
        args.TryGetValue(ArgScheduleId, out string? scheduleId);

        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (_isDisposed) return;
            if (string.Equals(action, ActionComplete, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(scheduleId))
            {
                // Complete silently in the background without popping open the sidebar
                _scheduleViewModel.MarkCompletedById(scheduleId);
                return;
            }

            if (string.Equals(action, ActionSnooze, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(scheduleId))
            {
                _scheduleViewModel.SnoozeById(scheduleId, SnoozeDuration);
                return;
            }

            // Clicking the toast body opens the sidebar on the Schedule tab
            RequestOpenScheduleTab?.Invoke();
        });
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _scanTimer.Stop();

        if (_isStarted)
        {
            ToastNotificationManagerCompat.OnActivated -= OnToastActivated;
            _scheduleViewModel.SchedulesMutated -= OnSchedulesMutated;
            _isStarted = false;
        }
    }
}
