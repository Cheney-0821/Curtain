using System.Globalization;

namespace Curtain.Core.Rendering;

// Figures for the trailing whole weeks that end today. Weeks start on Monday, and days without a
// reported bucket count as zero so weekday averages compare like with like.
public sealed record ActivityWindow(DateOnly First, DateOnly Last, long Total, DateOnly? BusiestDay, long BusiestTokens,
    IReadOnlyList<double> WeekdayAverages, IReadOnlyList<long> WeeklyTotals)
{
    public static DateOnly FirstDay(DateOnly today, int weeks) =>
        today.AddDays(-(((int)today.DayOfWeek + 6) % 7) - (weeks - 1) * 7);

    public static ActivityWindow Measure(IReadOnlyDictionary<DateOnly, long> days, DateOnly today, int weeks)
    {
        var first = FirstDay(today, weeks);
        var sums = new long[7];
        var counts = new int[7];
        var weekly = new long[weeks];
        long total = 0, busiest = 0;
        DateOnly? busiestDay = null;
        for (var day = first; day <= today; day = day.AddDays(1))
        {
            int row = ((int)day.DayOfWeek + 6) % 7;
            days.TryGetValue(day, out long tokens);
            sums[row] += tokens;
            counts[row]++;
            weekly[(day.DayNumber - first.DayNumber) / 7] += tokens;
            total += tokens;
            if (tokens > busiest) (busiest, busiestDay) = (tokens, day);
        }
        return new(first, today, total, busiestDay, busiest,
            sums.Select((sum, row) => counts[row] == 0 ? 0 : sum / (double)counts[row]).ToArray(), weekly);
    }
}

// Whole-history figures for a calendar of daily counts. The current streak still counts while today is
// empty, ending yesterday, so it does not reset at midnight before the first reply of the day.
public sealed record DailySummary(long Total, long Peak, int ActiveDays, int LongestStreak, int CurrentStreak)
{
    public static DailySummary Measure(IReadOnlyDictionary<DateOnly, long> days, DateOnly today)
    {
        var active = days.Where(pair => pair.Value > 0 && pair.Key <= today).Select(pair => pair.Key).ToHashSet();
        long total = days.Where(pair => pair.Key <= today).Sum(pair => pair.Value);
        long peak = days.Where(pair => pair.Key <= today).Select(pair => pair.Value).DefaultIfEmpty(0).Max();
        int longest = 0;
        foreach (var day in active)
        {
            if (active.Contains(day.AddDays(-1))) continue;
            int run = 1;
            while (active.Contains(day.AddDays(run))) run++;
            longest = Math.Max(longest, run);
        }
        var end = active.Contains(today) ? today : today.AddDays(-1);
        int current = 0;
        while (active.Contains(end.AddDays(-current))) current++;
        return new(total, peak, active.Count, longest, current);
    }
}

public static class TokenFormat
{
    // Chinese groups by 万 and 亿; other languages use K, M and B. Rounding never shows 1000K or 10000万.
    // Brief figures drop the decimal from 100 units up, for labels in narrow columns.
    public static string Compact(long value, CultureInfo culture, bool brief = false)
    {
        (long Size, string Unit)[] units = culture.TwoLetterISOLanguageName == "zh"
            ? [(100_000_000, "亿"), (10000, "万")] : [(1_000_000_000, "B"), (1_000_000, "M"), (1000, "K")];
        for (int i = 0; i < units.Length; i++)
        {
            if (value < units[i].Size) continue;
            double exact = value / (double)units[i].Size;
            double scaled = Math.Round(exact, brief && exact >= 99.95 ? 0 : 1);
            return i > 0 && scaled * units[i].Size >= units[i - 1].Size
                ? "1" + units[i - 1].Unit : scaled.ToString("0.#", culture) + units[i].Unit;
        }
        return value.ToString("N0", culture);
    }
}
