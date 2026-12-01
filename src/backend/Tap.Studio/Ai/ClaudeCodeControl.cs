using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tap.Studio.Ai;

/// <summary>
/// Asks the Claude Code CLI for its model catalog over the stream-json control channel — the
/// protocol the Agent SDK rides on. There is no <c>claude models</c> subcommand, but
/// <c>claude -p --input-format stream-json</c> accepts control requests on stdin, and the reply
/// to <c>initialize</c> carries the account's model picker: each entry has the alias
/// <c>--model</c> accepts (<c>opus</c>, <c>sonnet</c>, a pinned id), the id it currently
/// resolves to, a display name and a one-line description. No prompt is ever sent, so nothing is
/// billed; the process is killed as soon as the reply is in. A hand-maintained list rots every
/// time a model ships or retires, which is why this exists.
/// </summary>
internal static class ClaudeCodeControl
{
    private const string RequestId = "tap-models";

    /// <summary>The picker's "let Claude Code choose" entry. Not a model id <c>--model</c>
    /// accepts, so it is folded into <see cref="AiModelOption.IsDefault"/> on the alias it
    /// resolves to instead of being listed.</summary>
    private const string DefaultEntry = "default";

    private static readonly string InitializeRequest =
        JsonSerializer.Serialize(new ClaudeControlRequest(RequestId, new ClaudeControlBody("initialize")),
            ClaudeControlJson.Default.ClaudeControlRequest);

    public static async Task<IReadOnlyList<AiModelOption>> ProbeAsync(string cliPath, TimeSpan timeout, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = cliPath,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            // Neutral cwd: CLAUDE.md auto-discovery would otherwise pull the Studio's own
            // working directory into a session that exists only to read a list.
            WorkingDirectory = Path.TrimEndingDirectorySeparator(Path.GetTempPath()),
        };
        foreach (var a in new[] { "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose", "--no-session-persistence" })
            psi.ArgumentList.Add(a);
        psi.Environment["NO_COLOR"] = "1";

        using var proc = new Process { StartInfo = psi };
        try
        {
            proc.Start();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Could not spawn \"{cliPath}\" for a model probe: {ex.Message}");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        var token = timeoutCts.Token;

        // Drain stderr so a chatty CLI can't fill the pipe buffer and wedge itself.
        _ = Task.Run(async () =>
        {
            try { await proc.StandardError.ReadToEndAsync(CancellationToken.None).ConfigureAwait(false); }
            catch { /* process went away — nothing to drain */ }
        }, CancellationToken.None);

        try
        {
            await proc.StandardInput.WriteLineAsync(InitializeRequest.AsMemory(), token).ConfigureAwait(false);
            await proc.StandardInput.FlushAsync(token).ConfigureAwait(false);
            // stdin stays open: EOF would end the session before the control response arrives.

            while (await proc.StandardOutput.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            {
                if (line.Length == 0 || line[0] != '{') continue;
                ClaudeControlMessage? msg;
                try { msg = JsonSerializer.Deserialize(line, ClaudeControlJson.Default.ClaudeControlMessage); }
                catch { continue; }
                if (msg is not { Type: "control_response" } || msg.Response?.RequestId != RequestId) continue;

                if (string.Equals(msg.Response.Subtype, "error", StringComparison.Ordinal))
                    throw new InvalidOperationException($"Claude Code rejected the initialize request: {msg.Response.Error ?? "(no detail)"}");

                return ParseModels(msg.Response.Response?.Models);
            }

            throw new InvalidOperationException("Claude Code closed the stream without answering initialize.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException($"Claude Code model probe timed out after {timeout.TotalSeconds:0}s.");
        }
        finally
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { /* best effort */ }
        }
    }

    /// <summary>Turns the picker entries into options. The <c>default</c> entry is dropped
    /// (not a real model id) and the alias it resolves to is flagged as the default instead;
    /// when no alias matches — the default points at a model the picker doesn't list on its
    /// own — nothing is flagged rather than guessing.</summary>
    internal static IReadOnlyList<AiModelOption> ParseModels(IReadOnlyList<ClaudeModelInfo>? models)
    {
        if (models is not { Count: > 0 }) throw new InvalidOperationException("Claude Code returned no models.");

        var defaultResolved = models
            .FirstOrDefault(m => string.Equals(m.Value, DefaultEntry, StringComparison.Ordinal))?.ResolvedModel;

        var result = new List<AiModelOption>(models.Count);
        var defaultFlagged = false;
        foreach (var m in models)
        {
            if (string.IsNullOrWhiteSpace(m.Value) || string.Equals(m.Value, DefaultEntry, StringComparison.Ordinal)) continue;
            var isDefault = !defaultFlagged
                && defaultResolved is not null
                && string.Equals(m.ResolvedModel, defaultResolved, StringComparison.Ordinal);
            defaultFlagged |= isDefault;
            result.Add(new AiModelOption(
                m.Value,
                string.IsNullOrWhiteSpace(m.DisplayName) ? m.Value : m.DisplayName,
                string.IsNullOrWhiteSpace(m.Description) ? null : m.Description,
                isDefault));
        }

        if (result.Count == 0) throw new InvalidOperationException("Claude Code returned no selectable models.");
        return result;
    }
}

internal sealed record ClaudeControlRequest(
    [property: JsonPropertyName("request_id")] string RequestId,
    [property: JsonPropertyName("request")] ClaudeControlBody Request)
{
    [JsonPropertyName("type")] public string Type { get; init; } = "control_request";
}

internal sealed record ClaudeControlBody([property: JsonPropertyName("subtype")] string Subtype);

internal sealed record ClaudeControlMessage
{
    [JsonPropertyName("type")] public string? Type { get; init; }
    [JsonPropertyName("response")] public ClaudeControlResponse? Response { get; init; }
}

internal sealed record ClaudeControlResponse
{
    [JsonPropertyName("subtype")] public string? Subtype { get; init; }
    [JsonPropertyName("request_id")] public string? RequestId { get; init; }
    [JsonPropertyName("error")] public string? Error { get; init; }
    [JsonPropertyName("response")] public ClaudeInitializeResult? Response { get; init; }
}

internal sealed record ClaudeInitializeResult
{
    [JsonPropertyName("models")] public List<ClaudeModelInfo>? Models { get; init; }
}

internal sealed record ClaudeModelInfo
{
    [JsonPropertyName("value")] public string? Value { get; init; }
    [JsonPropertyName("resolvedModel")] public string? ResolvedModel { get; init; }
    [JsonPropertyName("displayName")] public string? DisplayName { get; init; }
    [JsonPropertyName("description")] public string? Description { get; init; }
}

[JsonSerializable(typeof(ClaudeControlRequest))]
[JsonSerializable(typeof(ClaudeControlMessage))]
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
internal partial class ClaudeControlJson : JsonSerializerContext;
