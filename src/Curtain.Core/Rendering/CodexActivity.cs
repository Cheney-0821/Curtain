using System.Globalization;
using System.Text.Json;

namespace Curtain.Core.Rendering;

public sealed record CodexActivity(long? Total = null, long? Peak = null, long? LongestTurnSeconds = null,
    long? LongestStreak = null, long? CurrentStreak = null, IReadOnlyDictionary<DateOnly, long>? Days = null)
{
    public static CodexActivity Read(JsonElement report)
    {
        if (report.ValueKind != JsonValueKind.Object) return new();
        report.TryGetProperty("summary", out var summary);
        Dictionary<DateOnly, long>? days = null;
        if (report.TryGetProperty("dailyUsageBuckets", out var buckets) && buckets.ValueKind == JsonValueKind.Array)
        {
            days = new();
            foreach (var item in buckets.EnumerateArray())
                if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("startDate", out var date) &&
                    date.ValueKind == JsonValueKind.String && DateOnly.TryParseExact(date.GetString(), "yyyy-MM-dd",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && Number(item, "tokens") is long count)
                    days[day] = count;
        }
        return new(Number(summary, "lifetimeTokens"), Number(summary, "peakDailyTokens"),
            Number(summary, "longestRunningTurnSec"), Number(summary, "longestStreakDays"), Number(summary, "currentStreakDays"), days);
    }

    private static long? Number(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var n) && n >= 0 ? n : null;
}
