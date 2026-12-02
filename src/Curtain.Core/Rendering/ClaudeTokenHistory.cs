using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;

namespace Curtain.Core.Rendering;

// Daily output tokens from the Claude Code session logs on this computer.
// Each log is read once, then only from its last complete line. A reply counts once at its largest reported
// output, even when a resumed session copies it into another log, which affects about a third of entries.
// The cache keeps hashes, offsets and daily sums only: no paths, message ids, prompts or replies.
// Daily sums keep their highest value, so a day stays after Claude Code removes its old logs.
// Not thread-safe: callers run one Read at a time.
public sealed class ClaudeTokenHistory(string directory, string? cacheFile)
{
    private const int CacheVersion = 1, EntrySize = 20;
    private readonly record struct Reply(int Day, long Tokens);
    private sealed class Log
    {
        public long Offset;
        public readonly Dictionary<ulong, Reply> Replies = [];
    }
    private readonly Dictionary<ulong, Log> _logs = [];
    private readonly SortedDictionary<int, long> _archive = [];
    private bool _loaded;

    public IReadOnlyDictionary<DateOnly, long>? Read()
    {
        if (!_loaded)
        {
            _loaded = true;
            Load();
        }
        bool changed = false;
        try
        {
            if (Directory.Exists(directory))
            {
                var seen = new HashSet<ulong>();
                var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
                foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*.jsonl", options))
                {
                    ulong key = Hash(file.FullName.ToUpperInvariant());
                    seen.Add(key);
                    if (!_logs.TryGetValue(key, out var log) || file.Length < log.Offset)
                    {
                        _logs[key] = log = new();
                        changed = true;
                    }
                    if (file.Length > log.Offset) changed |= ReadAppended(file, log);
                }
                foreach (ulong key in _logs.Keys.Where(key => !seen.Contains(key)).ToList())
                {
                    _logs.Remove(key);
                    changed = true;
                }
            }
            else if (_archive.Count == 0) return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Report what is known so far. */ }

        var best = new Dictionary<ulong, Reply>();
        foreach (var log in _logs.Values)
            foreach (var (id, reply) in log.Replies)
                if (!best.TryGetValue(id, out var known) || Better(reply, known)) best[id] = reply;
        var sums = new Dictionary<int, long>();
        foreach (var reply in best.Values) sums[reply.Day] = sums.GetValueOrDefault(reply.Day) + reply.Tokens;
        foreach (var (day, tokens) in sums)
        {
            if (tokens <= _archive.GetValueOrDefault(day)) continue;
            _archive[day] = tokens;
            changed = true;
        }
        if (changed) Save();
        return _archive.ToDictionary(pair => DateOnly.FromDayNumber(pair.Key), pair => pair.Value);
    }

    private static bool Better(Reply candidate, Reply known) =>
        candidate.Tokens > known.Tokens || (candidate.Tokens == known.Tokens && candidate.Day < known.Day);

    private static bool ReadAppended(FileInfo file, Log log)
    {
        long start = log.Offset;
        try
        {
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan);
            stream.Position = log.Offset;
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
                        Record(line, log);
                        log.Offset += line.Length + 1;
                        partial.Clear();
                        bytes = bytes[(end + 1)..];
                    }
                    partial.Write(bytes);
                }
                // Claude Code may still be writing the last record. It is read once its newline arrives.
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Retry the rest on the next read. */ }
        return log.Offset != start;
    }

    private static void Record(ReadOnlySpan<byte> line, Log log)
    {
        if (line.IndexOf("\"output_tokens\""u8) < 0 || line.IndexOf("\"assistant\""u8) < 0) return;
        try
        {
            var reader = new Utf8JsonReader(line);
            using var doc = JsonDocument.ParseValue(ref reader);
            var entry = doc.RootElement;
            if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("type", out var type) || !type.ValueEquals("assistant") ||
                !entry.TryGetProperty("timestamp", out var stamp) || stamp.ValueKind != JsonValueKind.String ||
                !stamp.TryGetDateTimeOffset(out var timestamp) || !entry.TryGetProperty("message", out var message) ||
                message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("id", out var id) ||
                id.ValueKind != JsonValueKind.String || id.GetString() is not { Length: > 0 } name ||
                !message.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object ||
                !usage.TryGetProperty("output_tokens", out var output) || output.ValueKind != JsonValueKind.Number ||
                !output.TryGetInt64(out long tokens) || tokens < 0) return;
            var reply = new Reply(DateOnly.FromDateTime(timestamp.LocalDateTime).DayNumber, tokens);
            ulong key = Hash(name);
            if (!log.Replies.TryGetValue(key, out var known) || Better(reply, known)) log.Replies[key] = reply;
        }
        catch (JsonException) { /* Skip incomplete or incompatible records. */ }
    }

    // FNV-1a keeps file and message identities in the cache without storing the names themselves.
    private static ulong Hash(string text)
    {
        ulong hash = 14695981039346656037;
        foreach (char c in text) hash = (hash ^ c) * 1099511628211;
        return hash;
    }

    private string RootKey => Hash(directory.ToUpperInvariant()).ToString("x16", CultureInfo.InvariantCulture);

    private void Load()
    {
        if (cacheFile is null || !File.Exists(cacheFile)) return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(cacheFile));
            var root = doc.RootElement;
            if (!root.TryGetProperty("version", out var version) || !version.TryGetInt32(out int number) || number != CacheVersion ||
                !root.TryGetProperty("root", out var folder) || !folder.ValueEquals(RootKey)) return;
            if (root.TryGetProperty("days", out var days) && days.ValueKind == JsonValueKind.Object)
                foreach (var day in days.EnumerateObject())
                    if (DateOnly.TryParseExact(day.Name, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) &&
                        day.Value.ValueKind == JsonValueKind.Number && day.Value.TryGetInt64(out long tokens) && tokens >= 0)
                        _archive[date.DayNumber] = tokens;
            if (!root.TryGetProperty("logs", out var logs) || logs.ValueKind != JsonValueKind.Object) return;
            foreach (var entry in logs.EnumerateObject())
            {
                if (!ulong.TryParse(entry.Name, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong key) ||
                    entry.Value.ValueKind != JsonValueKind.Object ||
                    !entry.Value.TryGetProperty("offset", out var offset) || !offset.TryGetInt64(out long position) || position < 0 ||
                    !entry.Value.TryGetProperty("replies", out var packed) || packed.ValueKind != JsonValueKind.String ||
                    !packed.TryGetBytesFromBase64(out var bytes) || bytes.Length % EntrySize != 0) continue;
                var log = new Log { Offset = position };
                for (int i = 0; i < bytes.Length; i += EntrySize)
                    log.Replies[BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(i))] = new(
                        BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(i + 8)), BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(i + 12)));
                _logs[key] = log;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            // An unreadable cache only costs one full scan.
            _logs.Clear();
            _archive.Clear();
        }
    }

    private void Save()
    {
        if (cacheFile is null) return;
        string temporary = cacheFile + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(cacheFile))!);
            using (var stream = File.Create(temporary))
            using (var json = new Utf8JsonWriter(stream))
            {
                json.WriteStartObject();
                json.WriteNumber("version", CacheVersion);
                json.WriteString("root", RootKey);
                json.WriteStartObject("days");
                foreach (var (day, tokens) in _archive)
                    json.WriteNumber(DateOnly.FromDayNumber(day).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), tokens);
                json.WriteEndObject();
                json.WriteStartObject("logs");
                foreach (var (key, log) in _logs)
                {
                    var bytes = new byte[log.Replies.Count * EntrySize];
                    int i = 0;
                    foreach (var (id, reply) in log.Replies)
                    {
                        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(i), id);
                        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i + 8), reply.Day);
                        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(i + 12), reply.Tokens);
                        i += EntrySize;
                    }
                    json.WriteStartObject(key.ToString("x16", CultureInfo.InvariantCulture));
                    json.WriteNumber("offset", log.Offset);
                    json.WriteBase64String("replies", bytes);
                    json.WriteEndObject();
                }
                json.WriteEndObject();
                json.WriteEndObject();
            }
            File.Move(temporary, cacheFile, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The in-memory state stays current and the next read saves it again.
            try { File.Delete(temporary); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
        }
    }
}
