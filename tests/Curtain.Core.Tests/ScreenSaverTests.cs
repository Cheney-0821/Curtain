using System.Text.Json;
using Curtain.Core.Rendering;
using Curtain.Core.Settings;

internal static class ScreenSaverTests
{
    internal static void Run(Action<bool, string> check)
    {
        CheckQuotaWindows(check);
        var account = CodexActivity.Read(JsonSerializer.Deserialize<JsonElement>("""
            {"summary":{"lifetimeTokens":10750000000,"peakDailyTokens":460000000,"currentStreakDays":0},
             "dailyUsageBuckets":[{"startDate":"2026-11-29","tokens":57},{"startDate":"bad","tokens":95},
               {"startDate":"2026-11-30","tokens":0},{"startDate":"2026-12-01","tokens":-4}]}
            """));
        check(account.Total == 10750000000L && account.CurrentStreak == 0 && account.LongestStreak is null &&
            account.Days?.Count == 2 && account.Days[new(2026, 11, 30)] == 0,
            "account activity preserves 64-bit totals, missing metrics, real zero days and valid dates");
        check(CodexActivity.Read(JsonSerializer.Deserialize<JsonElement>("""{"dailyUsageBuckets":null}""")).Days is null,
            "unavailable activity is distinct from a reported empty calendar");
        CheckActivityWindow(check);
        CheckClaudeHistory(check);
        CheckQuotaCache(check);
        var monday = new DateTime(2026, 11, 30, 9, 5, 0, DateTimeKind.Local);
        var plan = new ScreenSaverSchedule(Guid.NewGuid(), "Morning", 2, 545);
        var second = plan with { Id = Guid.NewGuid() };
        var clock = new ScreenSaverScheduleClock();
        check(clock.TakeDue([plan], monday.AddMinutes(-1)) is null &&
            clock.TakeDue([plan with { Enabled = false }], monday) is null, "schedule waits for its enabled local minute");
        check(clock.TakeDue([plan, second], monday) == plan && clock.TakeDue([second, plan], monday.AddSeconds(50)) is null,
            "coincident schedules open one screen saver and stay dismissed for the minute");
        check(clock.TakeDue([plan], monday.AddDays(1)) is null && clock.TakeDue([plan], monday.AddDays(7)) == plan,
            "schedule follows selected weekdays across weeks");
        string dir = Directory.CreateTempSubdirectory("curtain-saver-test-").FullName;
        try
        {
            var store = new CurtainUserSettingsStore(dir);
            File.WriteAllText(Path.Combine(dir, "settings.json"), "{}");
            check(store.Load().Settings is { UseScreenSaver: false, ScreenSaverSchedules.Length: 0 }, "old settings default to blur without schedules");
            store.Save(store.Load().Settings with { UseScreenSaver = true, ScreenSaverSchedules =
                [plan, plan, second with { MinuteOfDay = -1 }] });
            var saved = store.Load().Settings;
            check(saved.UseScreenSaver && saved.ScreenSaverSchedules.SequenceEqual([plan]), "valid schedules persist and invalid entries are isolated");

            var now = DateTimeOffset.Now;
            var day = DateOnly.FromDateTime(now.LocalDateTime);
            string claudeDir = Path.Combine(dir, "projects"), codexDir = Path.Combine(dir, "sessions");
            var claude = new LocalTokenUsage(claudeDir, false);
            var codex = new LocalTokenUsage(codexDir, true);
            check(claude.Read(day) is null && codex.Read(day) is null, "missing clients have no usage data");
            Directory.CreateDirectory(claudeDir);
            string file = Path.Combine(claudeDir, "session.jsonl");
            string Message(string id, int tokens, DateTimeOffset at) => JsonSerializer.Serialize(new {
                type = "assistant", timestamp = at, message = new { id, usage = new { output_tokens = tokens } } });
            string reply = Message("a", 8, now);
            File.WriteAllLines(file, [Message("old", 99, now.AddDays(-1)), Message("a", 2, now), reply]);
            File.WriteAllText(Path.Combine(claudeDir, "copy.jsonl"), reply + "\n");
            File.AppendAllText(file, Message("b", 7, now));
            check(claude.Read(day) == 8, "Claude streaming updates and copied messages count once in the local day");
            File.AppendAllText(file, "\ninvalid \"output_tokens\"\n");
            check(claude.Read(day) == 15 && claude.Read(day) == 15, "a partial last line counts only after completion and survives malformed neighbors");
            Directory.CreateDirectory(codexDir);
            string Event(int cumulative, int output, DateTimeOffset at) => JsonSerializer.Serialize(new {
                type = "event_msg", timestamp = at, payload = new { type = "token_count", info = new {
                    total_token_usage = new { total_tokens = cumulative }, last_token_usage = new { output_tokens = output } } } });
            File.WriteAllLines(Path.Combine(codexDir, "rollout.jsonl"),
                [Event(10, 4, now.AddDays(-1)), Event(10, 4, now), Event(20, 3, now), Event(20, 3, now.AddSeconds(1)), Event(28, 2, now)]);
            check(codex.Read(day) == 5, "Codex repeated cumulative counters and previous-day snapshots do not inflate output");
            check(claude.Read(day.AddDays(1)) == 0 && codex.Read(day.AddDays(1)) == 0, "local midnight starts a fresh day");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void CheckQuotaCache(Action<bool, string> check)
    {
        string dir = Directory.CreateTempSubdirectory("curtain-quota-cache-").FullName;
        try
        {
            string path = Path.Combine(dir, "data", "quota-cache.json");
            check(QuotaCache.Load(path).Count == 0, "a missing quota cache reads as empty");
            var reset = new DateTimeOffset(2026, 12, 1, 15, 0, 0, TimeSpan.Zero);
            var readAt = new DateTimeOffset(2026, 11, 30, 16, 0, 0, TimeSpan.FromHours(8));
            QuotaCache.Save(path, new Dictionary<string, QuotaCache.Entry>
            {
                ["claude"] = new(new(new(15, reset), new(71.5, null)), readAt),
                ["codex"] = new(new(null, new(42, reset), "Pro"), readAt)
            });
            var loaded = QuotaCache.Load(path);
            check(loaded["claude"].Quota.FiveHours == new QuotaWindow(15, reset) && loaded["claude"].Quota.SevenDays == new QuotaWindow(71.5, null) &&
                loaded["codex"].Quota is { FiveHours: null, PlanName: "Pro" } && loaded["codex"].ReadAt == readAt,
                "quota cache keeps percentages, reset times, plans and read times");
            File.WriteAllText(path, "{\"clients\":{\"claude\":{\"readAt\":\"bad\"},\"codex\":{\"readAt\":\"2026-11-30T08:00:00Z\",\"fiveHours\":{\"used\":180}}}}");
            loaded = QuotaCache.Load(path);
            check(!loaded.ContainsKey("claude") && loaded["codex"].Quota.FiveHours is null, "invalid cached readings are ignored");
            File.WriteAllText(path, "{ not json");
            check(QuotaCache.Load(path).Count == 0, "a damaged quota cache reads as empty");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    private static void CheckClaudeHistory(Action<bool, string> check)
    {
        string dir = Directory.CreateTempSubdirectory("curtain-claude-history-").FullName;
        try
        {
            string logs = Path.Combine(dir, "projects"), cache = Path.Combine(dir, "data", "claude-activity.json");
            check(new ClaudeTokenHistory(logs, cache).Read() is null, "Claude history is unavailable without logs or a cache");
            var today = DateOnly.FromDateTime(DateTime.Now);
            var yesterday = today.AddDays(-1);
            string Reply(string id, long tokens, DateOnly day) => JsonSerializer.Serialize(new
            {
                type = "assistant", timestamp = new DateTimeOffset(day.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Local)),
                message = new { id, usage = new { output_tokens = tokens } }
            });
            string first = Path.Combine(logs, "alpha", "first.jsonl"), resumed = Path.Combine(logs, "beta", "resumed.jsonl");
            Directory.CreateDirectory(Path.GetDirectoryName(first)!);
            Directory.CreateDirectory(Path.GetDirectoryName(resumed)!);
            File.WriteAllLines(first, [Reply("msg_secret_1", 5, yesterday), Reply("msg_secret_1", 9, yesterday), Reply("msg_secret_2", 4, today),
                """{"type":"user","message":{"content":"output_tokens assistant 999"}}"""]);
            File.WriteAllLines(resumed, [Reply("msg_secret_1", 9, yesterday), Reply("msg_secret_3", 6, today)]);
            var history = new ClaudeTokenHistory(logs, cache);
            var days = history.Read();
            check(days?.Count == 2 && days[yesterday] == 9 && days[today] == 10,
                "Claude history counts streamed and resumed replies once on their local day");
            File.AppendAllText(resumed, Reply("msg_secret_4", 100, today));
            check(history.Read()![today] == 10, "Claude history waits for the newline of a record still being written");
            File.AppendAllText(resumed, "\n");
            check(history.Read()![today] == 110, "Claude history reads only the completed tail of a growing log");

            File.AppendAllText(first, Reply("msg_secret_5", 1, today) + "\n" + Reply("msg_secret_3", 6, today) + "\n");
            days = new ClaudeTokenHistory(logs, cache).Read();
            check(days![yesterday] == 9 && days[today] == 111, "a restarted reader resumes from the cache and still removes copied replies");
            string saved = File.ReadAllText(cache);
            check(!saved.Contains("msg_secret") && !saved.Contains("first") && !saved.Contains("alpha"),
                "the Claude cache stores hashes instead of message ids or log paths");
            Directory.Delete(logs, recursive: true);
            days = new ClaudeTokenHistory(logs, cache).Read();
            check(days?.Count == 2 && days[yesterday] == 9 && days[today] == 111, "daily totals remain after Claude Code deletes old logs");
        }
        finally { Directory.Delete(dir, recursive: true); }

        var d = new DateOnly(2026, 11, 30);
        var summary = DailySummary.Measure(new Dictionary<DateOnly, long>
        {
            [d.AddDays(-5)] = 1, [d.AddDays(-4)] = 2, [d.AddDays(-2)] = 0, [d.AddDays(-1)] = 5, [d] = 3, [d.AddDays(1)] = 50
        }, d);
        check(summary == new DailySummary(11, 5, 4, 2, 2), "daily summary counts totals, active days and streaks up to today");
        check(DailySummary.Measure(new Dictionary<DateOnly, long> { [d.AddDays(-2)] = 1, [d.AddDays(-1)] = 1 }, d).CurrentStreak == 2,
            "the current streak still counts before today's first reply");
    }

    private static void CheckActivityWindow(Action<bool, string> check)
    {
        var today = new DateOnly(2026, 11, 30);
        var days = new Dictionary<DateOnly, long>
        {
            [new(2026, 11, 1)] = 999, [new(2026, 11, 23)] = 10, [new(2026, 11, 25)] = 30,
            [new(2026, 11, 29)] = 5, [today] = 7, [new(2026, 12, 1)] = 400
        };
        var window = ActivityWindow.Measure(days, today, 2);
        check(window.First == new DateOnly(2026, 11, 23) && window.Total == 52 && window.BusiestDay == new DateOnly(2026, 11, 25) &&
            window.BusiestTokens == 30 && window.WeeklyTotals.SequenceEqual([45L, 7L]),
            "activity window starts on Monday, ignores days outside it and keeps the partial current week");
        check(window.WeekdayAverages[0] == 8.5 && window.WeekdayAverages[1] == 0 && window.WeekdayAverages[2] == 30 &&
            window.WeekdayAverages[6] == 5, "weekday averages count missing days as zero and skip future days");
        check(ActivityWindow.Measure(new Dictionary<DateOnly, long>(), today, 26) is { Total: 0, BusiestDay: null, WeeklyTotals.Count: 26 },
            "an empty calendar has no busiest day");
        var zh = System.Globalization.CultureInfo.GetCultureInfo("zh-CN");
        var en = System.Globalization.CultureInfo.GetCultureInfo("en-US");
        check(TokenFormat.Compact(10_750_000_000, zh) == "107.5亿" && TokenFormat.Compact(99_999_999, zh) == "1亿" &&
            TokenFormat.Compact(46_000, zh) == "4.6万" && TokenFormat.Compact(9_999, zh) == "9,999",
            "Chinese token counts group by 万 and 亿 and round up across units");
        check(TokenFormat.Compact(460_000_000, en) == "460M" && TokenFormat.Compact(999_950, en) == "1M" &&
            TokenFormat.Compact(512, en) == "512", "English token counts use K, M and B");
        check(TokenFormat.Compact(5_536_000, zh, brief: true) == "554万" && TokenFormat.Compact(99_996_000, zh, brief: true) == "1亿" &&
            TokenFormat.Compact(7_340_000, en, brief: true) == "7.3M", "brief token counts drop decimals only from 100 units up");
    }

    private static void CheckQuotaWindows(Action<bool, string> check)
    {
        static JsonElement Json(string source) => JsonSerializer.Deserialize<JsonElement>(source);
        var codex = PlanQuota.FromCodex(Json("""
            {"rateLimits":{"limitId":"other","primary":{"windowDurationMins":300,"usedPercent":90}},
             "rateLimitsByLimitId":{"codex":{"primary":{"windowDurationMins":10080,"usedPercent":36},
               "secondary":{"windowDurationMins":300,"usedPercent":0,"resetsAt":1800000000}}}}
            """));
        check(codex.FiveHours?.UsedPercent == 0 && codex.SevenDays?.UsedPercent == 36,
            "Codex uses the account bucket and maps by window length even when the week comes first");
        var reset = DateTimeOffset.FromUnixTimeSeconds(1800000000);
        check(codex.FiveHours!.UsedAt(reset.AddSeconds(-1)) == 0 && codex.FiveHours.UsedAt(reset) is null,
            "expired percentages disappear at reset and a real zero stays visible before it");
        check(PlanQuota.FromCodex(Json("""{"rateLimits":{"primary":{"windowDurationMins":10080,"usedPercent":36}}}""")) ==
            new PlanQuota(null, new(36, null)), "single weekly Codex reading leaves 5 hours unknown");
        var pro = PlanQuota.FromCodex(Json("""
            {"rateLimitsByLimitId":{"codex":{"planType":"prolite","primary":{"windowDurationMins":10080,"usedPercent":40},"secondary":null}}}
            """));
        check(pro == new PlanQuota(null, new(40, null), "Pro"), "the Pro account reports a weekly quota only");
        var plus = PlanQuota.FromCodex(Json("""
            {"rateLimits":{"planType":"plus","primary":{"windowDurationMins":300,"usedPercent":0}}}
            """));
        check(plus == new PlanQuota(new(0, null), null, "Plus"), "a reported short window at zero is valid for another account");
        check(PlanQuota.FromCodex(Json("""{"rateLimits":{"planType":"unknown"}}""")) == new PlanQuota(),
            "an unrecognized plan never inherits the Pro label");
        check(PlanQuota.FromCodex(Json("""{"rateLimits":{"limitId":"other","primary":{"windowDurationMins":300,"usedPercent":68}}}""")) ==
            new PlanQuota(), "a secondary product bucket cannot masquerade as account usage");
        var claude = PlanQuota.FromClaude(Json("""
            {"rate_limits":{"five_hour":{"utilization":0.5,"resets_at":"2027-01-15T08:00:00Z"},
              "seven_day":{"utilization":100,"resets_at":null},"seven_day_opus":{"utilization":89}}}
            """));
        check(claude.FiveHours?.UsedPercent == 0.5 && claude.SevenDays?.UsedPercent == 100 &&
            claude.FiveHours.ResetsAt.HasValue, "Claude reports percentages directly including fractional and full usage");
        var rows = PlanQuota.FromClaude(Json("""
            {"rate_limits":{"limits":[{"kind":"weekly_scoped","percent":97},{"kind":"weekly_all","percent":28.2},
             {"kind":"session","percent":13}]}}
            """));
        check(rows == new PlanQuota(new(13, null), new(28.2, null)), "Claude meter rows use the overall weekly meter");
        check(PlanQuota.FromClaude(Json("""{"rate_limits":null,"rate_limits_available":false}""")) == new PlanQuota() &&
            PlanQuota.FromClaude(Json("""{"rate_limits":{"five_hour":{"utilization":109},"seven_day":{"utilization":null}}}""")) ==
            new PlanQuota(), "missing and invalid percentages stay unavailable");
    }
}
