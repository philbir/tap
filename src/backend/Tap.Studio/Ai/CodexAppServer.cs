using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tap.Studio.Ai;

/// <summary>
/// Asks the Codex CLI for its model catalog through <c>codex app-server</c>, which speaks
/// line-delimited JSON-RPC on stdio: <c>initialize</c> → <c>initialized</c> → <c>model/list</c>.
/// The reply is the same list the interactive <c>/model</c> picker shows, resolved against the
/// signed-in account (a ChatGPT login and an API key see different line-ups), with the
/// account's default flagged. There is no <c>codex models</c> subcommand and the ids rotate
/// fast — a hand-maintained list is wrong within weeks.
/// </summary>
internal static class CodexAppServer
{
    private const int InitializeId = 1;
    private const int ModelListId = 2;

    private const string InitializedNotification = """{"jsonrpc":"2.0","method":"initialized"}""";
    private const string ModelListRequest = """{"jsonrpc":"2.0","id":2,"method":"model/list","params":{}}""";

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
            WorkingDirectory = Path.TrimEndingDirectorySeparator(Path.GetTempPath()),
        };
        psi.ArgumentList.Add("app-server");
        psi.Environment["NO_COLOR"] = "1";

        using var proc = new Process { StartInfo = psi };
        try
        {
            proc.Start();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Could not spawn \"{cliPath} app-server\": {ex.Message}");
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
            await proc.StandardInput.WriteLineAsync(InitializeRequest().AsMemory(), token).ConfigureAwait(false);
            await proc.StandardInput.FlushAsync(token).ConfigureAwait(false);

            while (await proc.StandardOutput.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            {
                if (line.Length == 0 || line[0] != '{') continue;
                CodexRpcMessage? msg;
                try { msg = JsonSerializer.Deserialize(line, CodexAppServerJson.Default.CodexRpcMessage); }
                catch { continue; }
                if (msg?.Id is not (InitializeId or ModelListId)) continue;

                if (msg.Error is { } err)
                    throw new InvalidOperationException($"Codex app-server rejected {(msg.Id == InitializeId ? "initialize" : "model/list")}: {err.Message ?? "(no detail)"}");

                if (msg.Id == InitializeId)
                {
                    // The server only serves requests after the client confirms initialization.
                    await proc.StandardInput.WriteLineAsync(InitializedNotification.AsMemory(), token).ConfigureAwait(false);
                    await proc.StandardInput.WriteLineAsync(ModelListRequest.AsMemory(), token).ConfigureAwait(false);
                    await proc.StandardInput.FlushAsync(token).ConfigureAwait(false);
                    continue;
                }

                return ParseModels(msg.Result?.Data);
            }

            throw new InvalidOperationException("Codex app-server closed the stream without answering model/list.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException($"Codex model probe timed out after {timeout.TotalSeconds:0}s.");
        }
        finally
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { /* best effort */ }
        }
    }

    /// <summary>Hidden entries (internal review models and the like) are dropped; the
    /// account default keeps its flag so the UI can name it.</summary>
    internal static IReadOnlyList<AiModelOption> ParseModels(IReadOnlyList<CodexModelInfo>? data)
    {
        if (data is not { Count: > 0 }) throw new InvalidOperationException("Codex returned no models.");

        var result = new List<AiModelOption>(data.Count);
        foreach (var m in data)
        {
            if (m.Hidden == true) continue;
            var id = !string.IsNullOrWhiteSpace(m.Model) ? m.Model : m.Id;
            if (string.IsNullOrWhiteSpace(id)) continue;
            result.Add(new AiModelOption(
                id,
                string.IsNullOrWhiteSpace(m.DisplayName) ? id : m.DisplayName,
                string.IsNullOrWhiteSpace(m.Description) ? null : m.Description,
                m.IsDefault == true));
        }

        if (result.Count == 0) throw new InvalidOperationException("Codex returned no selectable models.");
        return result;
    }

    private static string InitializeRequest()
    {
        var version = typeof(CodexAppServer).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        return "{\"jsonrpc\":\"2.0\",\"id\":" + InitializeId
               + ",\"method\":\"initialize\",\"params\":{\"clientInfo\":{\"name\":\"tap-studio\",\"title\":\"Tap Studio\",\"version\":\""
               + JsonEncodedText.Encode(version) + "\"}}}";
    }
}

internal sealed record CodexRpcMessage
{
    [JsonPropertyName("id")] public int? Id { get; init; }
    [JsonPropertyName("result")] public CodexModelListResult? Result { get; init; }
    [JsonPropertyName("error")] public CodexRpcError? Error { get; init; }
}

internal sealed record CodexModelListResult
{
    [JsonPropertyName("data")] public List<CodexModelInfo>? Data { get; init; }
}

internal sealed record CodexModelInfo
{
    [JsonPropertyName("id")] public string? Id { get; init; }
    [JsonPropertyName("model")] public string? Model { get; init; }
    [JsonPropertyName("displayName")] public string? DisplayName { get; init; }
    [JsonPropertyName("description")] public string? Description { get; init; }
    [JsonPropertyName("hidden")] public bool? Hidden { get; init; }
    [JsonPropertyName("isDefault")] public bool? IsDefault { get; init; }
}

internal sealed record CodexRpcError
{
    [JsonPropertyName("message")] public string? Message { get; init; }
}

[JsonSerializable(typeof(CodexRpcMessage))]
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
internal partial class CodexAppServerJson : JsonSerializerContext;
