using System.Collections.Concurrent;

namespace Log4YM.Server.Services;

/// <summary>
/// Callsign lookups shared by everything that needs them during a QSO (the Log Entry panel's
/// focus lookup, QSO completion at save time, AI talk points), so one QSO costs one QRZ request.
/// </summary>
public interface ICallsignLookupService
{
    /// <summary>The station's QRZ record, from cache when recent, or null if QRZ has none.</summary>
    Task<QrzCallsignInfo?> LookupAsync(string callsign);
}

/// <summary>
/// Caches QRZ records for <see cref="CacheDuration"/>, and lets simultaneous requests for the same
/// call share one QRZ request. "No record" is not cached: QRZ returns the same null when it is not
/// configured, and caching that would hide lookups for a while after credentials are entered.
/// </summary>
public sealed class CallsignLookupService : ICallsignLookupService
{
    public static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(30);
    internal const int MaxEntries = 1000;

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<CallsignLookupService> _logger;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, (QrzCallsignInfo Info, DateTimeOffset At)> _cache = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<QrzCallsignInfo?>>> _inFlight = new();

    public CallsignLookupService(
        IServiceScopeFactory scopes,
        ILogger<CallsignLookupService> logger,
        TimeProvider? time = null)
    {
        _scopes = scopes;
        _logger = logger;
        _time = time ?? TimeProvider.System;
    }

    public async Task<QrzCallsignInfo?> LookupAsync(string callsign)
    {
        var key = callsign?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(key)) return null;

        if (_cache.TryGetValue(key, out var hit) && _time.GetUtcNow() - hit.At < CacheDuration)
        {
            return hit.Info;
        }

        var request = _inFlight.GetOrAdd(key, k => new Lazy<Task<QrzCallsignInfo?>>(() => FetchAsync(k)));
        try
        {
            return await request.Value;
        }
        finally
        {
            _inFlight.TryRemove(new KeyValuePair<string, Lazy<Task<QrzCallsignInfo?>>>(key, request));
        }
    }

    private async Task<QrzCallsignInfo?> FetchAsync(string key)
    {
        // QrzService is scoped; this service is shared, so each lookup gets its own scope
        using var scope = _scopes.CreateScope();
        var qrz = scope.ServiceProvider.GetRequiredService<IQrzService>();
        var info = await qrz.LookupCallsignAsync(key);

        if (info != null)
        {
            if (_cache.Count >= MaxEntries) Prune();
            _cache[key] = (info, _time.GetUtcNow());
        }
        return info;
    }

    /// <summary>Drop expired entries, then the oldest until there is room.</summary>
    private void Prune()
    {
        var now = _time.GetUtcNow();
        foreach (var (k, v) in _cache)
        {
            if (now - v.At >= CacheDuration) _cache.TryRemove(k, out _);
        }
        var excess = _cache.Count - MaxEntries + 1;
        if (excess <= 0) return;
        foreach (var k in _cache.OrderBy(e => e.Value.At).Take(excess).Select(e => e.Key).ToList())
        {
            _cache.TryRemove(k, out _);
        }
        _logger.LogDebug("Callsign cache pruned to {Count} entries", _cache.Count);
    }
}
