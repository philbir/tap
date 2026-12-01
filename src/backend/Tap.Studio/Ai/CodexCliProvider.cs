using System.Text.Json;
using System.Text.Json.Serialization;
using Tap.Execution.Variables;

namespace Tap.Studio.Ai;

/// <summary>
/// Drives the OpenAI Codex CLI (<c>codex</c>) as a subprocess. Chat goes through
/// <c>codex exec --json</c>, which prints a JSONL event stream we read the final
/// <c>agent_message</c> from; the model catalog comes from <c>codex app-server</c>
/// (see <see cref="CodexAppServer"/>). Codex has no system-prompt flag, so — like Copilot —
/// the system context is inlined as the leading section of the prompt.
/// </summary>
public sealed class CodexCliProvider : IAiProvider
{
    public const string ProviderName = "codex";
    private const string EnvOverride = "TAP_CODEX_CLI";

    /// <summary>Last-resort catalog, used only when the live app-server probe can't run (CLI
    /// missing, signed out, offline, or too old for <c>app-server</c>). OpenAI rotates the
    /// Codex line-up often, so treat this as a hint — <see cref="ListModelsAsync"/> prefers the
    /// live list and says so.</summary>
    private static readonly IReadOnlyList<AiModelOption> FallbackModels = new[]
    {
        new AiModelOption("gpt-6-astra", "GPT-6-Astra"),
        new AiModelOption("gpt-6-sol", "GPT-6-Sol"),
        new AiModelOption("gpt-6-luna", "GPT-6-Luna"),
        new AiModelOption("gpt-5.6-sol", "GPT-5.6-Sol"),
        new AiModelOption("gpt-5.6-terra", "GPT-5.6-Terra"),
        new AiModelOption("gpt-5.6-luna", "GPT-5.6-Luna"),
    };

    private static readonly ModelCatalogCache s_models = new();
    private static string? s_isolatedWorkDir;

    private readonly LocatedCli _cli;
    private readonly bool _authFound;

    public CodexCliProvider(string? model, string? cliPath)
    {
        // Empty means "don't pass --model" — the CLI then uses the account's own default.
        // Never bake a model id in here: ids go stale and Codex hard-fails on unknown ones.
        Model = string.IsNullOrWhiteSpace(model) ? "" : model.Trim();
        _cli = Locate(cliPath);
        _authFound = DetectAuth();
        SetupHint = BuildSetupHint(_cli, _authFound);
    }

    public string Name => ProviderName;
    public bool Configured => _cli.Found && _authFound;
    public string Model { get; }
    public string SetupHint { get; }

    internal static LocatedCli Locate(string? overridePath)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var candidates = new[]
        {
            Path.Combine(home, ".npm-global", "bin", "codex"),
            Path.Combine(home, ".local", "bin", "codex"),
            Path.Combine(home, ".bun", "bin", "codex"),
            "/opt/homebrew/bin/codex",
            "/usr/local/bin/codex",
        };
        return CliLocator.Locate("codex", candidates, Environment.GetEnvironmentVariable(EnvOverride), overridePath);
    }

    private static string CodexHome()
    {
        var fromEnv = Environment.GetEnvironmentVariable("CODEX_HOME")?.Trim();
        return !string.IsNullOrEmpty(fromEnv)
            ? fromEnv
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
    }

    private static bool DetectAuth()
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CODEX_API_KEY"))) return true;
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OPENAI_API_KEY"))) return true;
        return File.Exists(Path.Combine(CodexHome(), "auth.json"));
    }

    private static string BuildSetupHint(LocatedCli cli, bool authFound)
    {
        if (!cli.Found)
        {
            if (cli.Rejection is { } rejected) return rejected;
            return cli.Source is CliSource.Override or CliSource.Env
                ? $"Codex CLI path \"{cli.Command}\" does not exist. Set the full path in AI settings or {EnvOverride}."
                : "Install the Codex CLI (npm i -g @openai/codex) and run `codex login` once. "
                  + $"Tap checks common locations and PATH; you can also set the full path in AI settings or {EnvOverride}.";
        }
        return authFound
            ? $"Codex CLI found at {cli.Command}. Tap will spawn it for each request."
            : $"Codex CLI found at {cli.Command}. Run `codex login` once, or set OPENAI_API_KEY.";
    }

    // An empty, per-user directory for `codex exec` to run in. Codex reads AGENTS.md and
    // project rules from its working directory, and the assistant must not inherit the
    // Studio's own cwd (or the workspace) as agent context: the prompt already carries exactly
    // what the model should see. Per-user rather than shared temp, for the same reason the
    // Copilot provider isolates COPILOT_HOME.
    private static string IsolatedWorkDir()
    {
        if (s_isolatedWorkDir is not null) return s_isolatedWorkDir;
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(root)) root = Path.GetTempPath();
        var dir = Path.Combine(root, "tap", "codex-cwd");
        try
        {
            Directory.CreateDirectory(dir);
            if (!OperatingSystem.IsWindows())
            {
                try { File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
                catch { /* not ours to chmod, or a filesystem without modes — the path is still per-user */ }
            }
        }
        catch
        {
            dir = Path.TrimEndingDirectorySeparator(Path.GetTempPath());
        }
        s_isolatedWorkDir = dir;
        return dir;
    }

    public async Task<IReadOnlyDictionary<string, string?>> ValidateAsync(CancellationToken ct)
    {
        var detection = await DetectAsync(_cli.Command, ct).ConfigureAwait(false);
        if (!detection.Ok) throw new InvalidOperationException(detection.Error ?? "Codex CLI not found.");
        return new Dictionary<string, string?>
        {
            ["cliPath"] = detection.Path,
            ["cliVersion"] = detection.Version,
        };
    }

    public Task<AiModelCatalog> ListModelsAsync(CancellationToken ct)
    {
        if (!_cli.Found) return Task.FromResult(AiModelCatalog.Fallback(FallbackModels, SetupHint));
        return s_models.GetAsync(
            _cli.Command,
            token => CodexAppServer.ProbeAsync(_cli.Command, TimeSpan.FromSeconds(30), token),
            FallbackModels,
            ct);
    }

    public async Task<AiChatResult> ChatAsync(AiChatInput input, CancellationToken ct)
    {
        var useModel = string.IsNullOrWhiteSpace(input.Model) ? Model : input.Model!.Trim();
        var userPrompt = FlattenConversation(input.Messages);
        var combined = $"## Instructions\n\n{input.SystemPrompt}\n\n## Request\n\n{userPrompt}";

        // The assistant's contract is to return a tap-request block, so it should need no
        // tools — but Codex has no flag that removes them outright. The closest fence is a
        // read-only sandbox in an empty directory: the prompt splices in collection/variable text
        // read off disk, and a cloned workspace must not be able to talk the agent into writing or
        // running anything. --ignore-user-config keeps the user's MCP servers, hooks and notify
        // command out of the spawn (auth still comes from CODEX_HOME); --ephemeral keeps Tap's
        // calls out of their session history.
        var args = new List<string>
        {
            "exec",
            "--json",
            "--skip-git-repo-check",
            "--ephemeral",
            "--ignore-user-config",
            "--ignore-rules",
            "--sandbox", "read-only",
            "--color", "never",
            "-C", IsolatedWorkDir(),
        };
        if (!string.IsNullOrWhiteSpace(useModel)) { args.Add("--model"); args.Add(useModel); }
        args.Add("-"); // prompt on stdin

        var (code, stdout, stderr) = await CliLocator
            .RunAsync(_cli.Command, args, stdin: combined, TimeSpan.FromMinutes(3), ct)
            .ConfigureAwait(false);

        var parsed = CodexExecOutput.Parse(stdout);
        if (parsed.Error is not null) throw new InvalidOperationException($"Codex CLI: {parsed.Error}");
        if (code != 0 && parsed.Text.Length == 0)
            throw new InvalidOperationException($"Codex CLI exited with {code}: {(stderr.Trim().Length > 0 ? stderr.Trim() : "(no stderr)")}");
        if (parsed.Text.Length == 0)
            throw new InvalidOperationException("Codex CLI finished without an assistant message.");

        // The event stream doesn't name the model that served the turn, so when the account
        // default was used all we can report is the provider.
        return new AiChatResult(parsed.Text, string.IsNullOrEmpty(useModel) ? ProviderName : useModel, parsed.ToolCalls);
    }

    private static string FlattenConversation(IReadOnlyList<AiChatMessage> messages)
    {
        var lastUser = messages.LastOrDefault(m => string.Equals(m.Role, "user", StringComparison.OrdinalIgnoreCase));
        if (lastUser is null) return "";
        if (messages.Count <= 1) return lastUser.Content;
        var history = string.Join("\n\n", messages.Select(m =>
            string.Equals(m.Role, "user", StringComparison.OrdinalIgnoreCase) ? $"User: {m.Content}" : $"Assistant: {m.Content}"));
        return $"Conversation so far:\n\n{history}\n\nReply to the latest user message in markdown.";
    }

    public static async Task<CliDetection> DetectAsync(string? overridePath, CancellationToken ct)
    {
        var cli = Locate(overridePath);
        if (!cli.Found)
        {
            return new CliDetection(false, cli.Source == CliSource.Fallback ? null : cli.Command, cli.Source, null,
                cli.Rejection ?? (cli.Source == CliSource.Fallback
                    ? "Could not find Codex CLI in common install paths or PATH."
                    : $"Codex CLI path \"{cli.Command}\" does not exist or is not executable."));
        }
        try
        {
            var version = await CliLocator.GetVersionAsync(cli.Command,
                line => line.StartsWith("codex", StringComparison.OrdinalIgnoreCase), ct).ConfigureAwait(false);
            return new CliDetection(true, cli.Command, cli.Source, version, null);
        }
        catch (Exception e)
        {
            return new CliDetection(false, cli.Command, cli.Source, null, e.Message);
        }
    }
}

/// <summary>What one <c>codex exec --json</c> run said: the final assistant text, the tool
/// calls it made along the way, and the first fatal error if the turn failed.</summary>
internal sealed record CodexExecResult(string Text, IReadOnlyList<AiToolCall> ToolCalls, string? Error);

/// <summary>
/// Reads the JSONL event stream <c>codex exec --json</c> prints. The events that matter:
/// <c>item.completed</c> with an <c>agent_message</c> item (the reply — the last one wins,
/// earlier ones are running commentary), <c>item.completed</c> with a tool item
/// (<c>command_execution</c>, <c>web_search</c>, <c>file_change</c>, <c>mcp_tool_call</c>),
/// and <c>turn.failed</c> (fatal). Stream-level <c>error</c> events are ambiguous: the CLI
/// also uses them for retry chatter ("Reconnecting... 2/5") it recovers from on its own, so one
/// only counts when the turn never completed. Item-level <c>error</c> items are advisory
/// ("model metadata not found, using fallback") and never fail the turn — a real failure is
/// always followed by <c>turn.failed</c>.
/// </summary>
internal static class CodexExecOutput
{
    public static CodexExecResult Parse(string stdout)
    {
        var text = "";
        string? streamError = null; // latest `error` event — possibly just a retry notice
        string? turnFailure = null; // `turn.failed` — always fatal
        var turnCompleted = false;
        var toolCalls = new List<AiToolCall>();

        foreach (var line in stdout.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed[0] != '{') continue;
            CodexExecEvent? evt;
            try { evt = JsonSerializer.Deserialize(trimmed, CodexExecJson.Default.CodexExecEvent); }
            catch { continue; }
            if (evt is null) continue;

            switch (evt.Type)
            {
                case "item.completed" when evt.Item is { } item:
                    switch (item.Type)
                    {
                        case "agent_message" when !string.IsNullOrWhiteSpace(item.Text):
                            text = item.Text.Trim();
                            break;
                        case "command_execution":
                            toolCalls.Add(new AiToolCall("command_execution", Truncate(item.Command),
                                item.ExitCode is { } exit ? exit == 0 : StatusToSuccess(item.Status)));
                            break;
                        case "web_search":
                            toolCalls.Add(new AiToolCall("web_search", Truncate(item.Query), StatusToSuccess(item.Status) ?? true));
                            break;
                        case "file_change":
                            toolCalls.Add(new AiToolCall("file_change", null, StatusToSuccess(item.Status)));
                            break;
                        case "mcp_tool_call":
                            var name = string.IsNullOrEmpty(item.Server) ? item.Tool : $"{item.Server}/{item.Tool}";
                            toolCalls.Add(new AiToolCall("mcp_tool_call", Truncate(name), StatusToSuccess(item.Status)));
                            break;
                    }
                    break;
                case "error" when !string.IsNullOrWhiteSpace(evt.Message):
                    streamError = UnwrapError(evt.Message);
                    break;
                case "turn.failed" when evt.Error?.Message is { Length: > 0 } failed:
                    turnFailure ??= UnwrapError(failed);
                    break;
                case "turn.completed":
                    turnCompleted = true;
                    break;
            }
        }

        var error = turnFailure ?? (turnCompleted || text.Length > 0 ? null : streamError);
        return new CodexExecResult(text, toolCalls, error);
    }

    private static bool? StatusToSuccess(string? status) => status switch
    {
        "completed" => true,
        "failed" or "declined" => false,
        _ => null,
    };

    /// <summary>Codex forwards upstream API errors as a JSON document inside the message
    /// string. Pull the human sentence out of it when the shape is the usual one.</summary>
    internal static string UnwrapError(string message)
    {
        var trimmed = message.Trim();
        if (trimmed.Length == 0 || trimmed[0] != '{') return trimmed;
        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            if (doc.RootElement.TryGetProperty("error", out var err)
                && err.ValueKind == JsonValueKind.Object
                && err.TryGetProperty("message", out var inner)
                && inner.ValueKind == JsonValueKind.String
                && inner.GetString() is { Length: > 0 } s)
                return s;
            if (doc.RootElement.TryGetProperty("message", out var top)
                && top.ValueKind == JsonValueKind.String
                && top.GetString() is { Length: > 0 } t)
                return t;
        }
        catch (JsonException) { /* not JSON after all — show it verbatim */ }
        return trimmed;
    }

    private static string? Truncate(string? s, int max = 160)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim().ReplaceLineEndings(" ");
        return s.Length <= max ? s : s[..max] + "…";
    }
}

internal sealed record CodexExecEvent
{
    [JsonPropertyName("type")] public string? Type { get; init; }
    [JsonPropertyName("item")] public CodexExecItem? Item { get; init; }
    [JsonPropertyName("message")] public string? Message { get; init; }
    [JsonPropertyName("error")] public CodexExecError? Error { get; init; }
}

internal sealed record CodexExecItem
{
    [JsonPropertyName("id")] public string? Id { get; init; }
    [JsonPropertyName("type")] public string? Type { get; init; }
    [JsonPropertyName("text")] public string? Text { get; init; }
    [JsonPropertyName("command")] public string? Command { get; init; }
    [JsonPropertyName("exit_code")] public int? ExitCode { get; init; }
    [JsonPropertyName("status")] public string? Status { get; init; }
    [JsonPropertyName("query")] public string? Query { get; init; }
    [JsonPropertyName("server")] public string? Server { get; init; }
    [JsonPropertyName("tool")] public string? Tool { get; init; }
    [JsonPropertyName("message")] public string? Message { get; init; }
}

internal sealed record CodexExecError
{
    [JsonPropertyName("message")] public string? Message { get; init; }
}

[JsonSerializable(typeof(CodexExecEvent))]
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
internal partial class CodexExecJson : JsonSerializerContext;
