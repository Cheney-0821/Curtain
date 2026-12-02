using Curtain.Core.Storage;

internal static class StorageTests
{
    internal static void Run(Action<bool, string> check) => CheckClientStorage(check);

    private static void CheckClientStorage(Action<bool, string> check)
    {
        string root = Directory.CreateTempSubdirectory("curtain-storage-").FullName;
        try
        {
            void Write(string relative, int bytes)
            {
                string path = Path.Combine(root, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, new byte[bytes]);
            }
            Write(Path.Combine("sessions", "2026", "10", "a.jsonl"), 300);
            Write(Path.Combine("sessions", "2026", "11", "b.jsonl"), 500);
            Write(Path.Combine("sessions", "2026", "11", "30", "c.jsonl"), 200);
            Write(Path.Combine("sessions", "loose.json"), 7);
            Write("thread_history_1.sqlite", 90);
            Write(Path.Combine("Plugins", "x.bin"), 40);
            Write(Path.Combine("cache", "y.bin"), 13);
            Write("config.toml", 2);
            StorageRule[] rules = [new("chats", "sessions", "thread_history*"), new("worktrees", "worktrees"), new("plugins", "plugins", "skills")];
            var report = ClientStorage.Measure(root, rules, "sessions", groupDepth: 2, largest: 1)!;
            var sizes = report.Categories.ToDictionary(slice => slice.Key, slice => slice.Bytes);
            check(report.Total == 1152 && sizes["chats"] == 1097 && sizes["worktrees"] == 0 && sizes["plugins"] == 40 &&
                sizes[ClientStorage.Other] == 15 && report.Categories.Last().Key == ClientStorage.Other,
                "client storage groups top-level folders by rule, ignoring case and matching prefixes");
            check(report.Conversations is [{ Key: "2026-11", Bytes: 700 }] && report.RemainderGroups == 2 && report.RemainderBytes == 307,
                "conversation storage groups by month and folds smaller groups together");
            check(ClientStorage.Measure(Path.Combine(root, "missing"), rules, "sessions", 1) is null, "a missing client folder has no report");

            string project = Path.Combine(root, "projects", "D--work----");
            Directory.CreateDirectory(project);
            File.WriteAllLines(Path.Combine(project, "a.jsonl"),
                ["{\"type\":\"file-history-snapshot\"}", "{\"type\":\"user\",\"cwd\":\"D:\\\\work\\\\论文 \\\"draft\\\"\",\"message\":{}}"]);
            check(ClientStorage.ProjectDirectory(project) == "D:\\work\\论文 \"draft\"",
                "a Claude Code project shows the working directory its session log records");
            check(ClientStorage.ProjectDirectory(Path.Combine(root, "projects", "missing")) is null &&
                ClientStorage.ProjectDirectory(Path.Combine(root, "sessions")) is null, "a project without a log has no directory");
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            check(ClientStorage.Format(0, culture) == "0 B" && ClientStorage.Format(8_598_323, culture) == "8.2 MB" &&
                ClientStorage.Format(2_920_000_000, culture) == "2.7 GB" && ClientStorage.Format(512L << 20, culture) == "512 MB",
                "storage sizes use 1024-based units like Explorer");
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
