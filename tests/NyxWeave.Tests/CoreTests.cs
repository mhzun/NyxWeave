using NyxWeave.Core;
using NyxWeave.Tests.Support;

namespace NyxWeave.Tests;

public class CoreTests
{
    private static readonly DateTime Now = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void EffectiveStatus_NoDue_KeepsPending()
    {
        var t = new TodoItem { Status = TodoStatus.Pending, DueAt = null };
        Assert.Equal(TodoStatus.Pending, TodoStateMachine.EffectiveStatus(t, Now, 30));
    }

    [Fact]
    public void EffectiveStatus_PastDue_Overdue()
    {
        var t = new TodoItem { Status = TodoStatus.Pending, DueAt = Now.AddMinutes(-1) };
        Assert.Equal(TodoStatus.Overdue, TodoStateMachine.EffectiveStatus(t, Now, 30));
    }

    [Fact]
    public void EffectiveStatus_WithinLead_SoonDue()
    {
        var t = new TodoItem { Status = TodoStatus.Pending, DueAt = Now.AddMinutes(10) };
        Assert.Equal(TodoStatus.SoonDue, TodoStateMachine.EffectiveStatus(t, Now, 30));
    }

    [Fact]
    public void EffectiveStatus_FarDue_Pending()
    {
        var t = new TodoItem { Status = TodoStatus.Pending, DueAt = Now.AddMinutes(120) };
        Assert.Equal(TodoStatus.Pending, TodoStateMachine.EffectiveStatus(t, Now, 30));
    }

    [Fact]
    public void EffectiveStatus_InProgress_StaysRegardlessOfTime()
    {
        var t = new TodoItem { Status = TodoStatus.InProgress, DueAt = Now.AddHours(-5) };
        Assert.Equal(TodoStatus.InProgress, TodoStateMachine.EffectiveStatus(t, Now, 30));
    }

    [Fact]
    public void EffectiveStatus_Done_StaysDone()
    {
        var t = new TodoItem { Status = TodoStatus.Done, DueAt = Now.AddHours(-5) };
        Assert.Equal(TodoStatus.Done, TodoStateMachine.EffectiveStatus(t, Now, 30));
    }

    [Theory]
    [InlineData(TodoStatus.Pending, TodoStatus.InProgress, true)]
    [InlineData(TodoStatus.InProgress, TodoStatus.Done, true)]
    [InlineData(TodoStatus.Done, TodoStatus.Pending, true)]
    [InlineData(TodoStatus.Done, TodoStatus.Done, false)]
    [InlineData(TodoStatus.Pending, TodoStatus.Overdue, false)] // 超时由时间自动判定，非人工跳转
    public void CanTransition_Table(TodoStatus from, TodoStatus to, bool expected)
    {
        Assert.Equal(expected, TodoStateMachine.CanTransition(from, to));
    }

    [Fact]
    public void ComputeNextRun_Once_ReturnsRunAt()
    {
        var t = new ScheduledTaskItem { Schedule = ScheduleKind.Once, RunAt = Now };
        Assert.Equal(Now, AutomationEngine.ComputeNextRun(t, Now.AddMinutes(-10)));
    }

    [Fact]
    public void ComputeNextRun_Interval_FromLastRun()
    {
        var t = new ScheduledTaskItem { Schedule = ScheduleKind.Interval, IntervalMinutes = 30, LastRunAt = Now };
        var next = AutomationEngine.ComputeNextRun(t, Now.AddMinutes(5));
        Assert.Equal(Now.AddMinutes(30), next);
    }

    [Fact]
    public void ComputeNextRun_Interval_SkipsPastOccurrences()
    {
        var t = new ScheduledTaskItem { Schedule = ScheduleKind.Interval, IntervalMinutes = 30, LastRunAt = Now };
        var next = AutomationEngine.ComputeNextRun(t, Now.AddMinutes(95));
        Assert.Equal(Now.AddMinutes(120), next);
    }

    [Fact]
    public void ComputeNextRun_Daily_TomorrowIfPastToday()
    {
        // timeOfDay = 09:00, from 12:00 → tomorrow 09:00
        var t = new ScheduledTaskItem { Schedule = ScheduleKind.Daily, TimeOfDayMinutes = 9 * 60 };
        var next = AutomationEngine.ComputeNextRun(t, Now);
        Assert.Equal(new DateTime(2026, 6, 2, 9, 0, 0, DateTimeKind.Utc), next);
    }

    [Fact]
    public void ComputeNextRun_Daily_LaterTodayIfStillAhead()
    {
        var t = new ScheduledTaskItem { Schedule = ScheduleKind.Daily, TimeOfDayMinutes = 23 * 60 };
        var next = AutomationEngine.ComputeNextRun(t, Now);
        Assert.Equal(new DateTime(2026, 6, 1, 23, 0, 0, DateTimeKind.Utc), next);
    }

    [Fact]
    public void ComputeNextRun_Weekly_PicksNextMatchingDay()
    {
        // 2026-06-01 is Monday (DayOfWeek=1). Choose Wednesday(3) mask bit3.
        var t = new ScheduledTaskItem { Schedule = ScheduleKind.Weekly, TimeOfDayMinutes = 8 * 60, WeekDaysMask = 1 << 3 };
        var next = AutomationEngine.ComputeNextRun(t, Now);
        Assert.Equal(new DateTime(2026, 6, 3, 8, 0, 0, DateTimeKind.Utc), next);
    }

    [Fact]
    public void ComputeNextRun_Once_PastStillReturnsRunAt()
    {
        var t = new ScheduledTaskItem { Schedule = ScheduleKind.Once, RunAt = Now.AddDays(-1) };
        Assert.Equal(Now.AddDays(-1), AutomationEngine.ComputeNextRun(t, Now));
    }
}
