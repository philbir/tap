namespace Tap.Studio.Ai;

/// <summary>One selectable model exposed by a provider. <c>IsDefault</c> marks the model the
/// CLI would pick on its own when no <c>--model</c> is passed — the UI shows it as the
/// "provider default" so an empty selection isn't a mystery.</summary>
public sealed record AiModelOption(string Id, string? Name = null, string? Description = null, bool IsDefault = false);

/// <summary>Where a model catalog came from. <c>Live</c> means the CLI itself was asked and
/// answered; <c>Fallback</c> means the built-in list is standing in because the probe could not
/// run (CLI missing or too old, signed out, offline, timed out).</summary>
public enum AiModelSource { Live, Fallback }

/// <summary>A provider's model catalog plus its provenance. <c>Detail</c> carries the reason
/// when <c>Source</c> is <see cref="AiModelSource.Fallback"/>, so the settings page can say
/// *why* the list might be stale instead of silently showing hand-maintained ids.</summary>
public sealed record AiModelCatalog(IReadOnlyList<AiModelOption> Models, AiModelSource Source, string? Detail = null)
{
    public static AiModelCatalog Live(IReadOnlyList<AiModelOption> models) => new(models, AiModelSource.Live);

    public static AiModelCatalog Fallback(IReadOnlyList<AiModelOption> models, string? detail) => new(models, AiModelSource.Fallback, detail);

    /// <summary>The model flagged as the CLI's own default, if the catalog knows it.</summary>
    public AiModelOption? Default => Models.FirstOrDefault(m => m.IsDefault);
}

/// <summary>A single turn in the assistant conversation. <c>Role</c> is <c>user</c> or <c>assistant</c>.</summary>
public sealed record AiChatMessage(string Role, string Content);

/// <summary>Input to <see cref="IAiProvider.ChatAsync"/>: a system prompt plus the running
/// conversation. <c>Model</c> overrides the provider default when set.</summary>
public sealed record AiChatInput(string SystemPrompt, IReadOnlyList<AiChatMessage> Messages, string? Model);

/// <summary>Result of a chat call — the assistant reply text, the model that produced it,
/// and any tool calls the CLI ran along the way (empty when the provider runs without tools).</summary>
public sealed record AiChatResult(string Text, string Model, IReadOnlyList<AiToolCall> ToolCalls);

/// <summary>A single tool invocation surfaced from the CLI's event stream, shown in the UI so
/// the user can see what the assistant did (e.g. ran a shell command, fetched a URL).</summary>
public sealed record AiToolCall(string Name, string? Summary, bool? Success);

/// <summary>
/// Abstraction over a locally-installed AI coding CLI (GitHub Copilot CLI, Claude Code or
/// OpenAI Codex). We spawn the user's installed binary per request instead of bundling an
/// SDK — the same approach mango uses — so Tap.Studio carries no per-platform native
/// dependencies and the user's existing CLI auth is reused as-is.
/// </summary>
public interface IAiProvider
{
    /// <summary>Stable provider id: <c>copilot</c>, <c>claude-code</c> or <c>codex</c>.</summary>
    string Name { get; }

    /// <summary>True when both the CLI binary and an auth signal were found — i.e. a chat
    /// call has a reasonable chance of succeeding without further setup.</summary>
    bool Configured { get; }

    /// <summary>The default model this provider will use when a request doesn't pick one.
    /// Empty means "don't pass <c>--model</c>" — the CLI's own default applies.</summary>
    string Model { get; }

    /// <summary>Human-readable next step shown in the UI when something needs configuring.</summary>
    string SetupHint { get; }

    /// <summary>Cheap liveness probe — runs the CLI's <c>--version</c> and returns diagnostics.
    /// Throws when the CLI can't be found or run.</summary>
    Task<IReadOnlyDictionary<string, string?>> ValidateAsync(CancellationToken ct);

    /// <summary>Send the conversation to the CLI and return its reply.</summary>
    Task<AiChatResult> ChatAsync(AiChatInput input, CancellationToken ct);

    /// <summary>List the models the user can pick. Asks the CLI itself first; any failure
    /// degrades to the built-in catalog, flagged as such in <see cref="AiModelCatalog.Source"/>.
    /// Never throws for a missing or unresponsive CLI.</summary>
    Task<AiModelCatalog> ListModelsAsync(CancellationToken ct);
}
