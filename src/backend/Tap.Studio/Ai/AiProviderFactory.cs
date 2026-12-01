using Tap.Execution.Variables;
namespace Tap.Studio.Ai;

/// <summary>
/// Resolves the active <see cref="IAiProvider"/> from persisted AI settings, with a small
/// cache keyed on the settings signature (mirrors mango's <c>getProvider</c> /
/// <c>invalidateProvider</c>). Also exposes <see cref="FromConfig"/> so the <c>/test</c>
/// endpoint can validate draft settings without persisting them.
/// </summary>
public sealed class AiProviderFactory
{
    private readonly SystemSettingsStore _settings;
    private readonly Lock _gate = new();
    private IAiProvider? _cached;
    private string? _signature;

    public AiProviderFactory(SystemSettingsStore settings)
    {
        _settings = settings;
        _settings.Changed += Invalidate;
    }

    /// <summary>Every provider id the factory knows, in the order the settings UI lists them.</summary>
    public static readonly IReadOnlyList<string> ProviderNames =
        [CopilotCliProvider.ProviderName, ClaudeCodeProvider.ProviderName, CodexCliProvider.ProviderName];

    /// <summary>Canonical provider id for a user-supplied name; unknown or empty names fall
    /// back to Copilot, the historical default.</summary>
    public static string NormalizeProviderName(string? provider)
        => ProviderNames.FirstOrDefault(n => string.Equals(n, provider?.Trim(), StringComparison.OrdinalIgnoreCase))
           ?? CopilotCliProvider.ProviderName;

    /// <summary>Builds a provider for the given settings. <paramref name="settings"/> may be
    /// <c>null</c> (nothing saved yet) — that is the Copilot provider on auto-detection.</summary>
    public static IAiProvider FromConfig(StoredAiSettings? settings)
        => NormalizeProviderName(settings?.Provider) switch
        {
            ClaudeCodeProvider.ProviderName => new ClaudeCodeProvider(settings?.Model, settings?.ClaudeCliPath),
            CodexCliProvider.ProviderName => new CodexCliProvider(settings?.Model, settings?.CodexCliPath),
            _ => new CopilotCliProvider(settings?.Model, settings?.CopilotCliPath),
        };

    public IAiProvider Get()
    {
        var stored = _settings.GetAiSettings();
        var signature = string.Join('|',
            NormalizeProviderName(stored?.Provider), stored?.Model,
            stored?.CopilotCliPath, stored?.ClaudeCliPath, stored?.CodexCliPath);
        lock (_gate)
        {
            if (_cached is not null && _signature == signature) return _cached;
            _signature = signature;
            _cached = FromConfig(stored);
            return _cached;
        }
    }

    public void Invalidate()
    {
        lock (_gate)
        {
            _cached = null;
            _signature = null;
        }
    }
}
