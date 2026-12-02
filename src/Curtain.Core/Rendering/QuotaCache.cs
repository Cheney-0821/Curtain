using System.Text.Json;

namespace Curtain.Core.Rendering;

// The last quota reading per client, so the dashboard shows known values at once while a fresh query runs.
// It stores usage percentages, reset times and plan names only. An unreadable file reads as empty.
public static class QuotaCache
{
    public sealed record Entry(PlanQuota Quota, DateTimeOffset ReadAt);

    public static Dictionary<string, Entry> Load(string path)
    {
        var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        try
        {
            if (!File.Exists(path)) return entries;
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            if (!doc.RootElement.TryGetProperty("clients", out var clients) || clients.ValueKind != JsonValueKind.Object) return entries;
            foreach (var client in clients.EnumerateObject())
            {
                var value = client.Value;
                if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("readAt", out var at) ||
                    at.ValueKind != JsonValueKind.String || !at.TryGetDateTimeOffset(out var readAt)) continue;
                string? plan = value.TryGetProperty("plan", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() : null;
                entries[client.Name] = new(new(Window(value, "fiveHours"), Window(value, "sevenDays"), plan), readAt);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { entries.Clear(); }
        return entries;
    }

    public static void Save(string path, IReadOnlyDictionary<string, Entry> entries)
    {
        string temporary = path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            using (var stream = File.Create(temporary))
            using (var json = new Utf8JsonWriter(stream))
            {
                json.WriteStartObject();
                json.WriteNumber("version", 1);
                json.WriteStartObject("clients");
                foreach (var (client, entry) in entries)
                {
                    json.WriteStartObject(client);
                    json.WriteString("readAt", entry.ReadAt);
                    if (entry.Quota.PlanName is { } plan) json.WriteString("plan", plan);
                    Write(json, "fiveHours", entry.Quota.FiveHours);
                    Write(json, "sevenDays", entry.Quota.SevenDays);
                    json.WriteEndObject();
                }
                json.WriteEndObject();
                json.WriteEndObject();
            }
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temporary); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void Write(Utf8JsonWriter json, string name, QuotaWindow? window)
    {
        if (window is null) return;
        json.WriteStartObject(name);
        json.WriteNumber("used", window.UsedPercent);
        if (window.ResetsAt is { } reset) json.WriteString("resetsAt", reset);
        json.WriteEndObject();
    }

    private static QuotaWindow? Window(JsonElement client, string name)
    {
        if (!client.TryGetProperty(name, out var window) || window.ValueKind != JsonValueKind.Object ||
            !window.TryGetProperty("used", out var used) || used.ValueKind != JsonValueKind.Number ||
            !used.TryGetDouble(out double percent) || !double.IsFinite(percent) || percent is < 0 or > 100) return null;
        DateTimeOffset? resetsAt = window.TryGetProperty("resetsAt", out var reset) && reset.ValueKind == JsonValueKind.String &&
            reset.TryGetDateTimeOffset(out var stamp) ? stamp : null;
        return new(percent, resetsAt);
    }
}
