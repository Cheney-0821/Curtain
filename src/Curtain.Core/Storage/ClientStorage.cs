using System.Text.Json;
using System.Text.RegularExpressions;

namespace Curtain.Core.Storage;

// A top-level entry of a client's data folder belongs to the first rule naming it. A trailing * matches a prefix.
public sealed record StorageRule(string Category, params string[] Names)
{
    public bool Matches(string name) => Names.Any(rule => rule.EndsWith('*')
        ? name.StartsWith(rule[..^1], StringComparison.OrdinalIgnoreCase)
        : name.Equals(rule, StringComparison.OrdinalIgnoreCase));
}

// Label is a readable name for the group when one is known, such as a project's working directory.
public sealed record StorageSlice(string Key, long Bytes, string? Label = null);

// Categories follow the rule order with "other" last. Conversations lists the largest groups inside the
// conversation folder, largest first; Remainder holds every smaller group together.
public sealed record StorageReport(string Root, long Total, IReadOnlyList<StorageSlice> Categories,
    IReadOnlyList<StorageSlice> Conversations, int RemainderGroups, long RemainderBytes);

public static partial class ClientStorage
{
    public const string Other = "other";

    // Links are not followed, so a worktree or package link is neither counted twice nor walked in a loop.
    private static readonly EnumerationOptions Recursive = new()
    {
        RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint
    };
    private static readonly EnumerationOptions TopLevel = new()
    {
        IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint
    };

    // Returns null when the folder does not exist. Group keys join the first groupDepth folder names under the
    // conversation folder with "-", such as a project folder or "2026-11" for sessions/2026/11/….
    public static StorageReport? Measure(string root, IReadOnlyList<StorageRule> rules, string conversations,
        int groupDepth, int largest = 8)
    {
        var folder = new DirectoryInfo(root);
        if (!folder.Exists) return null;
        var sums = rules.Select(rule => rule.Category).Append(Other).Distinct().ToDictionary(key => key, _ => 0L);
        foreach (var entry in folder.EnumerateFileSystemInfos("*", TopLevel))
        {
            long bytes = entry is DirectoryInfo directory ? Size(directory) : ((FileInfo)entry).Length;
            sums[rules.FirstOrDefault(rule => rule.Matches(entry.Name))?.Category ?? Other] += bytes;
        }

        var groups = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var chats = new DirectoryInfo(Path.Combine(root, conversations));
        if (chats.Exists)
            foreach (var file in chats.EnumerateFiles("*", Recursive))
            {
                var parts = Path.GetRelativePath(chats.FullName, file.FullName).Split(Path.DirectorySeparatorChar);
                string key = string.Join("-", parts.Take(Math.Min(groupDepth, parts.Length - 1)));
                groups[key] = groups.GetValueOrDefault(key) + file.Length;
            }
        var ordered = groups.Select(pair => new StorageSlice(pair.Key, pair.Value))
            .OrderByDescending(slice => slice.Bytes).ThenBy(slice => slice.Key, StringComparer.OrdinalIgnoreCase).ToList();
        var rest = ordered.Skip(largest).ToList();
        return new(folder.FullName, sums.Values.Sum(), sums.Select(pair => new StorageSlice(pair.Key, pair.Value)).ToList(),
            ordered.Take(largest).ToList(), rest.Count, rest.Sum(slice => slice.Bytes));
    }

    // Claude Code names a project folder after its working directory with every other character replaced by "-",
    // which loses separators and non-ASCII letters. Its session logs record the directory itself as "cwd" near the top.
    public static string? ProjectDirectory(string projectFolder)
    {
        try
        {
            var logs = new DirectoryInfo(projectFolder).EnumerateFiles("*.jsonl", TopLevel)
                .OrderByDescending(file => file.LastWriteTimeUtc).Take(3);
            foreach (var log in logs)
            {
                using var reader = new StreamReader(new FileStream(log.FullName, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete));
                for (int i = 0; i < 64 && reader.ReadLine() is { } line; i++)
                    if (WorkingDirectory().Match(line) is { Success: true } match &&
                        JsonSerializer.Deserialize<string>(match.Groups[1].Value) is { Length: > 0 } directory)
                        return directory;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return null;
    }

    [GeneratedRegex(@"""cwd""\s*:\s*(""(?:[^""\\]|\\.)*"")")]
    private static partial Regex WorkingDirectory();

    private static long Size(DirectoryInfo directory) => directory.EnumerateFiles("*", Recursive).Sum(file => file.Length);

    // Explorer-style sizes: 1024-based units with up to one decimal.
    public static string Format(long bytes, IFormatProvider culture)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return (unit == 0 ? value.ToString("0", culture) : value.ToString(value >= 100 ? "0" : "0.#", culture)) + " " + units[unit];
    }
}
