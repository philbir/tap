namespace Tap.Studio.Ai;

/// <summary>
/// Memoizes a provider's live model probe per CLI path. Every probe costs a process spawn
/// (1–3s, sometimes a network round-trip inside the CLI), and the settings page and the
/// assistant pane both ask for the list, so a short TTL keeps the UI snappy without letting
/// the catalog go stale for long. Failures are never cached — the next call retries, and in the
/// meantime the caller's built-in list stands in, flagged as <see cref="AiModelSource.Fallback"/>
/// with the failure reason so the user can see why the list might be off.
/// </summary>
internal sealed class ModelCatalogCache
{
    private static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(10);

    private readonly TimeSpan _ttl;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private (string CliPath, DateTimeOffset FetchedAt, IReadOnlyList<AiModelOption> Models)? _entry;

    public ModelCatalogCache(TimeSpan? ttl = null) => _ttl = ttl ?? DefaultTtl;

    /// <param name="cliPath">Cache key — a different binary may well know different models.</param>
    /// <param name="probe">Asks the CLI. Throws on any failure; the message becomes the fallback detail.</param>
    /// <param name="fallback">Built-in list used when the probe fails.</param>
    public async Task<AiModelCatalog> GetAsync(
        string cliPath,
        Func<CancellationToken, Task<IReadOnlyList<AiModelOption>>> probe,
        IReadOnlyList<AiModelOption> fallback,
        CancellationToken ct)
    {
        if (TryRead(cliPath) is { } fresh) return AiModelCatalog.Live(fresh);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (TryRead(cliPath) is { } cached) return AiModelCatalog.Live(cached);
            var models = await probe(ct).ConfigureAwait(false);
            if (models.Count == 0) throw new InvalidOperationException("The CLI returned no models.");
            _entry = (cliPath, DateTimeOffset.UtcNow, models);
            return AiModelCatalog.Live(models);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            return AiModelCatalog.Fallback(fallback, e.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    private IReadOnlyList<AiModelOption>? TryRead(string cliPath)
        => _entry is { } c && c.CliPath == cliPath && DateTimeOffset.UtcNow - c.FetchedAt < _ttl
            ? c.Models
            : null;
}
