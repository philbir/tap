using System.Text.Json;
using Tap.Studio.Ai;

namespace Tap.Tests.Studio;

/// <summary>
/// The AI providers spawn a CLI and read its output; these pin the parsers against recorded
/// output from real runs (Claude Code 2.1, Codex 0.157, Copilot CLI) so a shape change in a
/// CLI shows up here as a failing test rather than as an empty model dropdown.
/// </summary>
public class AiCliOutputTests
{
    // -- Claude Code: `initialize` control response -------------------------------------------

    private const string ClaudeInitialize = """
        {"type":"control_response","response":{"subtype":"success","request_id":"tap-models","response":{"commands":[],"models":[
          {"value":"default","resolvedModel":"claude-opus-5-5","displayName":"Default (recommended)","description":"Use the default model (currently Opus 5.5)"},
          {"value":"opus","resolvedModel":"claude-opus-5-5","displayName":"Opus","description":"Opus 5.5 · Best for everyday, complex tasks"},
          {"value":"claude-fable-5-1","resolvedModel":"claude-fable-5-1","displayName":"Fable","description":"Fable 5.1 · Most capable"},
          {"value":"sonnet","resolvedModel":"claude-sonnet-5","displayName":"Sonnet","description":"Sonnet 5 · Efficient for routine tasks"},
          {"value":"haiku","resolvedModel":"claude-haiku-4-5-20251001","displayName":"Haiku"}
        ]}}}
        """;

    [Fact]
    public void Claude_models_drop_the_default_entry_and_flag_the_alias_it_resolves_to()
    {
        var msg = JsonSerializer.Deserialize(ClaudeInitialize, ClaudeControlJson.Default.ClaudeControlMessage)!;
        var models = ClaudeCodeControl.ParseModels(msg.Response!.Response!.Models);

        Assert.Equal(["opus", "claude-fable-5-1", "sonnet", "haiku"], models.Select(m => m.Id));
        Assert.DoesNotContain(models, m => m.Id == "default");

        var opus = Assert.Single(models, m => m.IsDefault);
        Assert.Equal("opus", opus.Id);
        Assert.Equal("Opus", opus.Name);
        Assert.Equal("Opus 5.5 · Best for everyday, complex tasks", opus.Description);

        // No description → null, not an empty string, so the UI can skip the line.
        Assert.Null(models.Single(m => m.Id == "haiku").Description);
    }

    [Fact]
    public void Claude_models_flag_nothing_when_the_default_resolves_to_an_unlisted_model()
    {
        var models = ClaudeCodeControl.ParseModels(
        [
            new ClaudeModelInfo { Value = "default", ResolvedModel = "claude-something-new" },
            new ClaudeModelInfo { Value = "sonnet", ResolvedModel = "claude-sonnet-5", DisplayName = "Sonnet" },
        ]);

        Assert.Equal(["sonnet"], models.Select(m => m.Id));
        Assert.DoesNotContain(models, m => m.IsDefault);
    }

    [Fact]
    public void Claude_models_reject_an_empty_or_default_only_list()
    {
        Assert.Throws<InvalidOperationException>(() => ClaudeCodeControl.ParseModels(null));
        Assert.Throws<InvalidOperationException>(() => ClaudeCodeControl.ParseModels([]));
        Assert.Throws<InvalidOperationException>(() => ClaudeCodeControl.ParseModels(
            [new ClaudeModelInfo { Value = "default", ResolvedModel = "claude-opus-5-5" }]));
    }

    [Fact]
    public void Claude_control_request_is_the_shape_the_cli_expects()
    {
        var json = JsonSerializer.Serialize(
            new ClaudeControlRequest("tap-models", new ClaudeControlBody("initialize")),
            ClaudeControlJson.Default.ClaudeControlRequest);

        using var doc = JsonDocument.Parse(json);
        Assert.Equal("control_request", doc.RootElement.GetProperty("type").GetString());
        Assert.Equal("tap-models", doc.RootElement.GetProperty("request_id").GetString());
        Assert.Equal("initialize", doc.RootElement.GetProperty("request").GetProperty("subtype").GetString());
    }

    // -- Codex: app-server `model/list` -----------------------------------------------------

    private const string CodexModelList = """
        {"id":2,"result":{"data":[
          {"id":"gpt-6-astra","model":"gpt-6-astra","displayName":"GPT-6-Astra","description":"Frontier intelligence.","hidden":false,"isDefault":true},
          {"id":"gpt-6-sol","model":"gpt-6-sol","displayName":"GPT-6-Sol","description":"Workhorse model.","hidden":false,"isDefault":false},
          {"id":"codex-auto-review","model":"codex-auto-review","displayName":"Codex Auto Review","hidden":true,"isDefault":false},
          {"id":"gpt-5.5","model":"gpt-5.5","displayName":"GPT-5.5","description":"Legacy coding model.","hidden":false,"isDefault":false}
        ]}}
        """;

    [Fact]
    public void Codex_models_skip_hidden_entries_and_keep_the_account_default()
    {
        var msg = JsonSerializer.Deserialize(CodexModelList, CodexAppServerJson.Default.CodexRpcMessage)!;
        var models = CodexAppServer.ParseModels(msg.Result!.Data);

        Assert.Equal(["gpt-6-astra", "gpt-6-sol", "gpt-5.5"], models.Select(m => m.Id));
        var def = Assert.Single(models, m => m.IsDefault);
        Assert.Equal("gpt-6-astra", def.Id);
        Assert.Equal("GPT-6-Astra", def.Name);
        Assert.Equal("Frontier intelligence.", def.Description);
    }

    [Fact]
    public void Codex_models_reject_an_empty_or_all_hidden_list()
    {
        Assert.Throws<InvalidOperationException>(() => CodexAppServer.ParseModels(null));
        Assert.Throws<InvalidOperationException>(() => CodexAppServer.ParseModels([]));
        Assert.Throws<InvalidOperationException>(() => CodexAppServer.ParseModels(
            [new CodexModelInfo { Id = "x", Model = "x", Hidden = true }]));
    }

    [Fact]
    public void Codex_rpc_error_is_surfaced_by_the_message_shape()
    {
        var msg = JsonSerializer.Deserialize(
            """{"id":2,"error":{"code":-32600,"message":"not signed in"}}""",
            CodexAppServerJson.Default.CodexRpcMessage)!;
        Assert.Equal(2, msg.Id);
        Assert.Equal("not signed in", msg.Error!.Message);
    }

    // -- Codex: `exec --json` event stream ---------------------------------------------------

    [Fact]
    public void Codex_exec_reply_is_the_last_agent_message()
    {
        var stdout = """
            {"type":"thread.started","thread_id":"01a0e43d"}
            {"type":"turn.started"}
            {"type":"item.completed","item":{"id":"item_0","type":"agent_message","text":"Let me look."}}
            {"type":"item.completed","item":{"id":"item_1","type":"agent_message","text":"pong"}}
            {"type":"turn.completed","usage":{"input_tokens":19008,"output_tokens":5}}
            """;

        var result = CodexExecOutput.Parse(stdout);

        Assert.Equal("pong", result.Text);
        Assert.Null(result.Error);
        Assert.Empty(result.ToolCalls);
    }

    [Fact]
    public void Codex_exec_surfaces_tool_items_with_their_outcome()
    {
        var stdout = """
            {"type":"item.started","item":{"id":"item_0","type":"command_execution","command":"ls -la","status":"in_progress"}}
            {"type":"item.completed","item":{"id":"item_0","type":"command_execution","command":"ls -la","aggregated_output":"...","exit_code":0,"status":"completed"}}
            {"type":"item.completed","item":{"id":"item_1","type":"command_execution","command":"cat missing.txt","exit_code":1,"status":"failed"}}
            {"type":"item.completed","item":{"id":"item_2","type":"web_search","query":"tap studio docs"}}
            {"type":"item.completed","item":{"id":"item_3","type":"mcp_tool_call","server":"tap","tool":"send_request","status":"completed"}}
            {"type":"item.completed","item":{"id":"item_4","type":"agent_message","text":"done"}}
            """;

        var result = CodexExecOutput.Parse(stdout);

        Assert.Equal("done", result.Text);
        Assert.Collection(result.ToolCalls,
            t => { Assert.Equal("command_execution", t.Name); Assert.Equal("ls -la", t.Summary); Assert.True(t.Success); },
            t => { Assert.Equal("command_execution", t.Name); Assert.Equal("cat missing.txt", t.Summary); Assert.False(t.Success); },
            t => { Assert.Equal("web_search", t.Name); Assert.Equal("tap studio docs", t.Summary); Assert.True(t.Success); },
            t => { Assert.Equal("mcp_tool_call", t.Name); Assert.Equal("tap/send_request", t.Summary); Assert.True(t.Success); });
    }

    [Fact]
    public void Codex_exec_failure_unwraps_the_upstream_api_error()
    {
        // Recorded from `codex exec -m no-such-model`: an advisory item error, then the real one
        // twice (stream-level `error` and `turn.failed`), each wrapping the API's JSON body.
        var stdout = """
            {"type":"thread.started","thread_id":"01a0e440"}
            {"type":"item.completed","item":{"id":"item_0","type":"error","message":"Model metadata for `no-such-model` not found. Defaulting to fallback metadata."}}
            {"type":"turn.started"}
            {"type":"error","message":"{\"type\":\"error\",\"status\":400,\"error\":{\"type\":\"invalid_request_error\",\"message\":\"The 'no-such-model' model is not supported when using Codex with a ChatGPT account.\"}}"}
            {"type":"turn.failed","error":{"message":"{\"type\":\"error\",\"status\":400,\"error\":{\"type\":\"invalid_request_error\",\"message\":\"The 'no-such-model' model is not supported when using Codex with a ChatGPT account.\"}}"}}
            """;

        var result = CodexExecOutput.Parse(stdout);

        Assert.Equal("The 'no-such-model' model is not supported when using Codex with a ChatGPT account.", result.Error);
        Assert.Equal("", result.Text);
    }

    [Fact]
    public void Codex_exec_retry_notices_do_not_fail_a_turn_that_recovers()
    {
        // Recorded from a flaky connection: the CLI reports each reconnect as an `error`
        // event, then finishes the turn normally.
        var stdout = """
            {"type":"thread.started","thread_id":"01a0e441"}
            {"type":"turn.started"}
            {"type":"error","message":"Reconnecting... 1/5 (stream disconnected before completion: invalid peer certificate: UnknownIssuer)"}
            {"type":"error","message":"Reconnecting... 2/5 (stream disconnected before completion: invalid peer certificate: UnknownIssuer)"}
            {"type":"item.completed","item":{"id":"item_0","type":"agent_message","text":"pong"}}
            {"type":"turn.completed","usage":{"input_tokens":1,"output_tokens":1}}
            """;

        var result = CodexExecOutput.Parse(stdout);

        Assert.Null(result.Error);
        Assert.Equal("pong", result.Text);
    }

    [Fact]
    public void Codex_exec_stream_error_is_fatal_only_when_nothing_completed()
    {
        var stdout = """
            {"type":"thread.started","thread_id":"01a0e442"}
            {"type":"turn.started"}
            {"type":"error","message":"Reconnecting... 5/5 (stream disconnected before completion)"}
            """;

        var result = CodexExecOutput.Parse(stdout);

        Assert.Equal("Reconnecting... 5/5 (stream disconnected before completion)", result.Error);
        Assert.Equal("", result.Text);
    }

    [Fact]
    public void Codex_exec_item_level_errors_alone_do_not_fail_the_turn()
    {
        var stdout = """
            {"type":"item.completed","item":{"id":"item_0","type":"error","message":"Model metadata not found. Defaulting to fallback metadata."}}
            {"type":"item.completed","item":{"id":"item_1","type":"agent_message","text":"still fine"}}
            {"type":"turn.completed","usage":{}}
            """;

        var result = CodexExecOutput.Parse(stdout);

        Assert.Null(result.Error);
        Assert.Equal("still fine", result.Text);
    }

    [Theory]
    [InlineData("plain text", "plain text")]
    [InlineData("""{"error":{"message":"inner"}}""", "inner")]
    [InlineData("""{"message":"top"}""", "top")]
    [InlineData("""{"unrelated":1}""", """{"unrelated":1}""")]
    [InlineData("{not json", "{not json")]
    public void Codex_error_unwrapping_prefers_the_nested_message(string raw, string expected)
        => Assert.Equal(expected, CodexExecOutput.UnwrapError(raw));

    [Fact]
    public void Codex_exec_ignores_noise_lines()
    {
        var stdout = """
            Reading additional input from stdin...
            not json at all
            {"type":"item.completed","item":{"id":"item_0","type":"agent_message","text":"ok"}}
            """;

        Assert.Equal("ok", CodexExecOutput.Parse(stdout).Text);
    }

    // -- Copilot: ACP `session/new` ------------------------------------------------------------

    [Fact]
    public void Copilot_models_flag_the_current_model_as_default()
    {
        var models = CopilotAcp.ParseModels(
        [
            new AcpModelInfo { ModelId = "auto", Name = "Auto" },
            new AcpModelInfo { ModelId = "claude-sonnet-5", Name = "Claude Sonnet 5" },
            new AcpModelInfo { ModelId = "gpt-5.6-sol", Name = "" },
            new AcpModelInfo { ModelId = " ", Name = "blank" },
        ], currentModelId: "claude-sonnet-5");

        Assert.Equal(["auto", "claude-sonnet-5", "gpt-5.6-sol"], models.Select(m => m.Id));
        Assert.Equal("claude-sonnet-5", Assert.Single(models, m => m.IsDefault).Id);
        // A blank name falls back to the id rather than an empty label.
        Assert.Equal("gpt-5.6-sol", models.Single(m => m.Id == "gpt-5.6-sol").Name);
    }

    // -- Catalog provenance -------------------------------------------------------------------

    [Fact]
    public async Task Catalog_cache_falls_back_with_the_reason_and_retries_after_a_failure()
    {
        var cache = new ModelCatalogCache();
        var fallback = new[] { new AiModelOption("built-in") };
        var calls = 0;

        var first = await cache.GetAsync("/bin/cli", _ => { calls++; throw new InvalidOperationException("signed out"); }, fallback, CancellationToken.None);
        Assert.Equal(AiModelSource.Fallback, first.Source);
        Assert.Equal("signed out", first.Detail);
        Assert.Same(fallback, first.Models);

        // Failures are not cached: the next call probes again and, once it succeeds, is live.
        var live = new[] { new AiModelOption("fresh", IsDefault: true) };
        var second = await cache.GetAsync("/bin/cli", _ => { calls++; return Task.FromResult<IReadOnlyList<AiModelOption>>(live); }, fallback, CancellationToken.None);
        Assert.Equal(AiModelSource.Live, second.Source);
        Assert.Null(second.Detail);
        Assert.Equal("fresh", second.Default!.Id);

        // ...and a success is served from cache without another spawn.
        var third = await cache.GetAsync("/bin/cli", _ => { calls++; throw new InvalidOperationException("should not run"); }, fallback, CancellationToken.None);
        Assert.Equal(AiModelSource.Live, third.Source);
        Assert.Equal(2, calls);

        // A different binary is a different catalog.
        var other = await cache.GetAsync("/other/cli", _ => { calls++; throw new InvalidOperationException("other"); }, fallback, CancellationToken.None);
        Assert.Equal(AiModelSource.Fallback, other.Source);
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task Catalog_cache_treats_an_empty_live_list_as_a_failure()
    {
        var cache = new ModelCatalogCache();
        var fallback = new[] { new AiModelOption("built-in") };

        var result = await cache.GetAsync("/bin/cli", _ => Task.FromResult<IReadOnlyList<AiModelOption>>([]), fallback, CancellationToken.None);

        Assert.Equal(AiModelSource.Fallback, result.Source);
        Assert.Same(fallback, result.Models);
    }

    [Theory]
    [InlineData(null, "copilot")]
    [InlineData("", "copilot")]
    [InlineData("Copilot", "copilot")]
    [InlineData("claude-code", "claude-code")]
    [InlineData(" CODEX ", "codex")]
    [InlineData("openai", "copilot")]
    public void Provider_names_normalize_to_a_known_id(string? raw, string expected)
        => Assert.Equal(expected, AiProviderFactory.NormalizeProviderName(raw));
}
