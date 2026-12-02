using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Curtain.Core.Rendering;

namespace Curtain.App.Services;

// Query the signed-in clients. Neither protocol requires a model turn or access to credential files.
internal static class ClientQuotaReader
{
    internal static Task<PlanQuota> ClaudeAsync() => QueryAsync("claude",
        ["-p", "--verbose", "--input-format", "stream-json", "--output-format", "stream-json",
         "--no-session-persistence", "--tools", "", "--setting-sources", "user", "--strict-mcp-config",
         "--settings", """{"disableAllHooks":true}"""], async (client, token) =>
        {
            await SendAsync(client, """{"type":"control_request","request_id":"quota","request":{"subtype":"get_usage"}}""", token);
            var message = await ReceiveAsync(client, value =>
                value.TryGetProperty("type", out var type) && type.ValueEquals("control_response") &&
                value.TryGetProperty("response", out var reply) && reply.TryGetProperty("request_id", out var id) &&
                id.ValueEquals("quota"), token);
            var response = message.GetProperty("response");
            return response.TryGetProperty("response", out var report) ? PlanQuota.FromClaude(report) : new();
        }, new PlanQuota());

    internal static Task<PlanQuota> CodexAsync() => ReadCodexAsync(
        """{"id":2,"method":"account/rateLimits/read"}""", PlanQuota.FromCodex, new PlanQuota());

    internal static Task<CodexActivity> ActivityAsync() => ReadCodexAsync(
        """{"id":2,"method":"account/usage/read"}""", CodexActivity.Read, new CodexActivity());

    private static Task<T> ReadCodexAsync<T>(string request, Func<JsonElement, T> parse, T missing) =>
        QueryAsync("codex", ["app-server", "--listen", "stdio://"],
        async (client, token) =>
        {
            await SendAsync(client, """{"id":1,"method":"initialize","params":{"clientInfo":{"name":"curtain","version":"1.0"}}}""", token);
            var init = await ReceiveAsync(client, value => HasId(value, 1), token);
            if (!init.TryGetProperty("result", out _)) return missing;
            await SendAsync(client, """{"method":"initialized"}""", token);
            await SendAsync(client, request, token);
            var message = await ReceiveAsync(client, value => HasId(value, 2), token);
            return message.TryGetProperty("result", out var report) ? parse(report) : missing;
        }, missing);

    private static bool HasId(JsonElement value, int expected) =>
        value.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number &&
        id.TryGetInt32(out int number) && number == expected;

    private static async Task SendAsync(Process client, string message, CancellationToken token)
    {
        await client.StandardInput.WriteLineAsync(message.AsMemory(), token).ConfigureAwait(false);
        await client.StandardInput.FlushAsync(token).ConfigureAwait(false);
    }

    private static async Task<JsonElement> ReceiveAsync(Process client, Func<JsonElement, bool> matches, CancellationToken token)
    {
        while (await client.StandardOutput.ReadLineAsync(token).ConfigureAwait(false) is { } line)
        {
            using var document = JsonDocument.Parse(line);
            if (document.RootElement.ValueKind == JsonValueKind.Object && matches(document.RootElement))
                return document.RootElement.Clone();
        }
        throw new EndOfStreamException();
    }

    private static async Task<T> QueryAsync<T>(string name, string[] arguments,
        Func<Process, CancellationToken, Task<T>> query, T missing)
    {
        try
        {
            if (FindExecutable(name) is not { } file) return missing;
            var start = new ProcessStartInfo(file)
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath(),
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
            };
            foreach (var arg in arguments) start.ArgumentList.Add(arg);
            // A quota query must never update Claude Code in the background, and skipping the check saves seconds.
            if (name == "claude") start.Environment["DISABLE_AUTOUPDATER"] = "1";
            using var client = Process.Start(start);
            if (client is null) return missing;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            // Drain diagnostics to prevent a full pipe from blocking either client.
            var stderr = client.StandardError.BaseStream.CopyToAsync(Stream.Null);
            try { return await query(client, timeout.Token).ConfigureAwait(false); }
            finally
            {
                try
                {
                    client.StandardInput.Close();
                    if (!client.HasExited && !client.WaitForExit(400)) client.Kill(entireProcessTree: true);
                }
                finally { await stderr.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or
            InvalidOperationException or JsonException or OperationCanceledException or TimeoutException or
            System.Runtime.InteropServices.COMException) { return missing; }
    }

    private static string? FindExecutable(string name)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var paths = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(path => path.Trim().Trim('"')).Where(Path.IsPathFullyQualified)
            .Append(Path.Combine(home, ".local", "bin"));
        foreach (var path in paths)
        {
            string exe = Path.Combine(path, name + ".exe");
            if (File.Exists(exe)) return exe;
            string npm = Path.Combine(path, "node_modules");
            string[] candidates = name == "claude"
                ? [Path.Combine(npm, "@anthropic-ai", "claude-code", "bin", "claude.exe")]
                : [Path.Combine(npm, "@openai", "codex", "vendor", "x86_64-pc-windows-msvc", "codex", "codex.exe"),
                   Path.Combine(npm, "@openai", "codex", "node_modules", "@openai", "codex-win32-x64",
                       "vendor", "x86_64-pc-windows-msvc", "codex", "codex.exe")];
            foreach (string candidate in candidates)
                if (File.Exists(candidate)) return candidate;
        }
        if (name == "codex")
        {
            var packages = new global::Windows.Management.Deployment.PackageManager()
                .FindPackagesForUser("", "OpenAI.Codex_2p2nqsd0c76g0");
            foreach (var package in packages)
            {
                string exe = Path.Combine(package.InstalledLocation.Path, "app", "resources", "codex.exe");
                if (File.Exists(exe)) return exe;
            }
        }
        return null;
    }
}
