using System.Text.Json;

namespace Curtain.Core.Rendering;

public sealed record QuotaWindow(double UsedPercent, DateTimeOffset? ResetsAt)
{
    public double? UsedAt(DateTimeOffset now) => ResetsAt <= now ? null : UsedPercent;
}

public sealed record PlanQuota(QuotaWindow? FiveHours = null, QuotaWindow? SevenDays = null, string? PlanName = null)
{
    public static PlanQuota FromCodex(JsonElement result)
    {
        var buckets = Field(result, "rateLimitsByLimitId");
        var quota = Field(buckets, "codex");
        if (quota.ValueKind != JsonValueKind.Object) quota = Field(result, "rateLimits");
        var id = Field(quota, "limitId");
        if (id.ValueKind == JsonValueKind.String && id.GetString() != "codex") return new();
        QuotaWindow? shortWindow = null, week = null;
        foreach (string key in new[] { "primary", "secondary" })
        {
            var window = Field(quota, key);
            var duration = Field(window, "windowDurationMins");
            if (duration.ValueKind != JsonValueKind.Number || !duration.TryGetInt32(out int minutes)) continue;
            var reading = ReadWindow(window, "usedPercent", "resetsAt");
            if (minutes == 300) shortWindow = reading;
            if (minutes == 10080) week = reading;
        }
        var plan = Field(quota, "planType");
        string? name = plan.ValueKind == JsonValueKind.String ? plan.GetString() switch
        {
            "prolite" or "pro" => "Pro",
            "plus" => "Plus",
            "free" => "Free",
            "go" => "Go",
            "team" => "Team",
            "business" => "Business",
            "enterprise" => "Enterprise",
            "edu" => "Edu",
            _ => null
        } : null;
        return new(shortWindow, week, name);
    }

    public static PlanQuota FromClaude(JsonElement report)
    {
        var quota = Field(report, "rate_limits");
        var rows = Field(quota, "limits");
        if (rows.ValueKind != JsonValueKind.Array)
            return new(ReadWindow(Field(quota, "five_hour"), "utilization", "resets_at"),
                ReadWindow(Field(quota, "seven_day"), "utilization", "resets_at"));
        QuotaWindow? shortWindow = null, week = null;
        foreach (var row in rows.EnumerateArray())
        {
            var kind = Field(row, "kind");
            if (kind.ValueKind != JsonValueKind.String) continue;
            var reading = ReadWindow(row, "percent", "resets_at");
            if (kind.ValueEquals("session")) shortWindow = reading;
            if (kind.ValueEquals("weekly_all")) week = reading;
        }
        return new(shortWindow, week);
    }

    private static QuotaWindow? ReadWindow(JsonElement window, string percentKey, string resetKey)
    {
        var percent = Field(window, percentKey);
        if (percent.ValueKind != JsonValueKind.Number || !percent.TryGetDouble(out var used) ||
            !double.IsFinite(used) || used is < 0 or > 100) return null;
        var reset = Field(window, resetKey);
        DateTimeOffset? resetsAt = null;
        if (reset.ValueKind == JsonValueKind.Number && reset.TryGetInt64(out long seconds) && seconds is >= 0 and <= 253402300799)
            resetsAt = DateTimeOffset.FromUnixTimeSeconds(seconds);
        else if (reset.ValueKind == JsonValueKind.String && reset.TryGetDateTimeOffset(out var stamp))
            resetsAt = stamp;
        else if (reset.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            return null;
        return new(used, resetsAt);
    }

    private static JsonElement Field(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;
}
