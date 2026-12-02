using System.Buffers;
using System.Text.Json;

namespace Curtain.Core.Rendering;

// Only aggregate generated tokens recorded by the local clients. No prompts or paths leave the reader.
public sealed class LocalTokenUsage(string directory, bool codex)
{
    private readonly Dictionary<string, Cursor> _files = new(StringComparer.OrdinalIgnoreCase);
    private DateOnly _day;

    private sealed class Cursor
    {
        public long Offset;
        public long? LastCodexTotal;
        public readonly Dictionary<string, long> Counts = new(StringComparer.Ordinal);
    }

    public long? Read(DateOnly day)
    {
        if (day != _day) { _files.Clear(); _day = day; }
        try
        {
            if (!Directory.Exists(directory)) return null;
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false };
            var totals = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*.jsonl", options))
            {
                if (DateOnly.FromDateTime(file.LastWriteTime) < day) continue;
                if (!_files.TryGetValue(file.FullName, out var cursor) || file.Length < cursor.Offset)
                    _files[file.FullName] = cursor = new();
                if (file.Length > cursor.Offset) ReadAppended(file, cursor);
                foreach (var (id, count) in cursor.Counts)
                    totals[id] = Math.Max(totals.GetValueOrDefault(id), count);
            }
            return totals.Values.Sum();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private void ReadAppended(FileInfo file, Cursor cursor)
    {
        using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan);
        stream.Position = cursor.Offset;
        var buffer = ArrayPool<byte>.Shared.Rent(65536);
        var partial = new ArrayBufferWriter<byte>();
        try
        {
            int size;
            while ((size = stream.Read(buffer)) > 0)
            {
                ReadOnlySpan<byte> bytes = buffer.AsSpan(0, size);
                int end;
                while ((end = bytes.IndexOf((byte)'\n')) >= 0)
                {
                    var line = bytes[..end];
                    if (partial.WrittenCount > 0)
                    {
                        partial.Write(line);
                        line = partial.WrittenSpan;
                    }
                    Record(line, cursor);
                    cursor.Offset += line.Length + 1;
                    partial.Clear();
                    bytes = bytes[(end + 1)..];
                }
                partial.Write(bytes);
            }
            // A writer may still be appending the last JSON record. Retry it after its newline arrives.
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private void Record(ReadOnlySpan<byte> line, Cursor cursor)
    {
        if (line.IndexOf("\"output_tokens\""u8) < 0) return;
        try
        {
            var reader = new Utf8JsonReader(line);
            using var doc = JsonDocument.ParseValue(ref reader);
            var entry = doc.RootElement;
            if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("timestamp", out var stamp) ||
                stamp.ValueKind != JsonValueKind.String || !stamp.TryGetDateTimeOffset(out var timestamp)) return;
            long count;
            string? id;
            if (codex)
            {
                if (String(entry, "type") != "event_msg" || !Object(entry, "payload", out var payload) ||
                    String(payload, "type") != "token_count" || !Object(payload, "info", out var info) ||
                    !Object(info, "total_token_usage", out var total) || !Number(total, "total_tokens", out var cumulative) ||
                    !Object(info, "last_token_usage", out var last) || !Number(last, "output_tokens", out count)) return;
                if (cursor.LastCodexTotal == cumulative) return;
                cursor.LastCodexTotal = cumulative;
                id = $"{timestamp.UtcTicks}/{cumulative}";
            }
            else
            {
                if (String(entry, "type") != "assistant" || !Object(entry, "message", out var message) ||
                    !Object(message, "usage", out var usage) || !Number(usage, "output_tokens", out count)) return;
                id = String(message, "id");
            }
            if (DateOnly.FromDateTime(timestamp.LocalDateTime) == _day && !string.IsNullOrEmpty(id))
                cursor.Counts[id] = Math.Max(cursor.Counts.GetValueOrDefault(id), count);
        }
        catch (JsonException) { /* Skip incomplete or incompatible records from client logs. */ }
    }

    private static string? String(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Object(JsonElement obj, string key, out JsonElement value) =>
        obj.TryGetProperty(key, out value) && value.ValueKind == JsonValueKind.Object;

    private static bool Number(JsonElement obj, string key, out long number)
    {
        number = 0;
        return obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt64(out number) && number >= 0;
    }
}
