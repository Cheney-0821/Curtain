using System.Text.Json.Serialization;

namespace Curtain.Core.Settings;

// Days uses the DayOfWeek bit positions (Sunday = bit 0).
public sealed record ScreenSaverSchedule(Guid Id, string Name, int Days, int MinuteOfDay, bool Enabled = true)
{
    [JsonIgnore]
    public bool IsValid => Id != Guid.Empty && !string.IsNullOrWhiteSpace(Name) && Name.Length <= 80 &&
        Days is > 0 and <= 127 && MinuteOfDay is >= 0 and < 1440;

    public bool Includes(DayOfWeek day) => (Days & (1 << (int)day)) != 0;
}

public sealed class ScreenSaverScheduleClock
{
    private readonly Dictionary<Guid, DateOnly> _fired = new();

    public ScreenSaverSchedule? TakeDue(IEnumerable<ScreenSaverSchedule> schedules, DateTime localTime)
    {
        var date = DateOnly.FromDateTime(localTime);
        var minute = localTime.Hour * 60 + localTime.Minute;
        ScreenSaverSchedule? first = null;
        foreach (var schedule in schedules)
        {
            if (!schedule.Enabled || !schedule.Includes(localTime.DayOfWeek) || schedule.MinuteOfDay != minute ||
                (_fired.TryGetValue(schedule.Id, out var previous) && previous >= date)) continue;
            _fired[schedule.Id] = date;
            first ??= schedule;
        }
        return first;
    }
}
