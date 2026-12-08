using System.Text.Json.Serialization;

namespace UsagiNotes.Core;

public enum NotePriority { Normal, High, Low }
public enum RepeatRule { None, Daily, Weekly, Monthly }

public sealed class TodoItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Text { get; set; } = "";
    public bool Done { get; set; }
}

public sealed class Note
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public List<TodoItem> Todos { get; set; } = [];
    public NotePriority Priority { get; set; }
    public DateOnly Date { get; set; } = DateOnly.FromDateTime(DateTime.Today);
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? ReminderAt { get; set; }
    public RepeatRule Repeat { get; set; }

    // Preserve the original wall clock and month day across DST gaps and short months.
    [JsonInclude] internal int AnchorDay { get; set; }
    [JsonInclude] internal TimeSpan AnchorTime { get; set; }
}

public sealed record NoteRevision(DateTimeOffset SavedAt, Note Snapshot);

internal static class ReminderCalendar
{
    internal static DateTimeOffset? Next(Note note, DateTimeOffset now)
    {
        if (note.Repeat == RepeatRule.None || note.ReminderAt is not { } scheduled) return null;
        var zone = TimeZoneInfo.Local;
        var previous = TimeZoneInfo.ConvertTime(scheduled, zone).Date;
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        DateTime candidate;
        if (note.Repeat == RepeatRule.Monthly)
        {
            candidate = MonthDate(today.Year, today.Month, note.AnchorDay);
            if (candidate <= previous || AtLocalTime(candidate, note.AnchorTime, zone) <= now)
            {
                if (today.Year == 9999 && today.Month == 12) return null;
                var nextMonth = new DateTime(today.Year, today.Month, 1).AddMonths(1);
                candidate = MonthDate(nextMonth.Year, nextMonth.Month, note.AnchorDay);
            }
        }
        else
        {
            int step = note.Repeat == RepeatRule.Weekly ? 7 : 1;
            int periods = Math.Max(1, (today - previous).Days / step);
            if ((DateTime.MaxValue.Date - previous).Days < periods * step) return null;
            candidate = previous.AddDays(periods * step);
            if (AtLocalTime(candidate, note.AnchorTime, zone) <= now)
            {
                if ((DateTime.MaxValue.Date - candidate).Days < step) return null;
                candidate = candidate.AddDays(step);
            }
        }
        return AtLocalTime(candidate, note.AnchorTime, zone);
    }

    private static DateTime MonthDate(int year, int month, int day) =>
        new(year, month, Math.Min(day, DateTime.DaysInMonth(year, month)));

    private static DateTimeOffset AtLocalTime(DateTime date, TimeSpan time, TimeZoneInfo zone)
    {
        var local = DateTime.SpecifyKind(date + time, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(1);
        var offset = zone.IsAmbiguousTime(local)
            ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset);
    }
}
