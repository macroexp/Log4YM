using Log4YM.Contracts.Models;
using Log4YM.Server.Core.Database;

namespace Log4YM.Server.Services;

/// <summary>
/// QSO frequencies are stored in kHz. Before 780a4ae (March 2026) ADIF import stored the
/// ADIF FREQ value as is, in MHz, and nothing converted those records afterwards, so ADIF
/// export and QRZ upload divide them by 1000 a second time. This finds those records and
/// converts them. Running it again changes nothing, so it can run on every start.
/// </summary>
public static class QsoFrequencyUnits
{
    /// <summary>
    /// The kHz value for a frequency stored in MHz by mistake, or null when the stored
    /// value is already kHz (or can't be judged). The QSO's band decides: a value is
    /// MHz when read as MHz it falls in that band and read as kHz it doesn't. With no
    /// usable band, it is MHz only when it names a band in MHz and none in kHz.
    /// </summary>
    public static double? LegacyMhzToKhz(double? frequency, string? band)
    {
        if (frequency is not double f || !double.IsFinite(f) || f <= 0 || f >= 1e9) return null;

        var asKhz = BandHelper.GetBand((long)Math.Round(f * 1_000));
        var asMhz = BandHelper.GetBand((long)Math.Round(f * 1_000_000));
        var stored = band?.Trim();

        if (!string.IsNullOrEmpty(stored) && !stored.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
        {
            if (asKhz.Equals(stored, StringComparison.OrdinalIgnoreCase)) return null;
            return asMhz.Equals(stored, StringComparison.OrdinalIgnoreCase) ? f * 1_000 : null;
        }

        return asKhz == "Unknown" && asMhz != "Unknown" ? f * 1_000 : null;
    }
}

/// <summary>
/// Converts QSOs stored with an MHz frequency to kHz, once at startup, in the background.
/// </summary>
public class QsoFrequencyUnitMigrationService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<QsoFrequencyUnitMigrationService> _logger;

    public QsoFrequencyUnitMigrationService(IServiceScopeFactory scopeFactory, ILogger<QsoFrequencyUnitMigrationService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var repo = scope.ServiceProvider.GetRequiredService<IQsoRepository>();
            var fixedCount = await MigrateAsync(repo, stoppingToken);
            if (fixedCount > 0)
            {
                _logger.LogInformation(
                    "Converted {Count} QSO frequencies stored in MHz to kHz; QSOs already synced to QRZ are now marked modified",
                    fixedCount);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            // No database configured yet, or it is unreachable: try again on the next start
            _logger.LogWarning(ex, "Skipped the QSO frequency unit check");
        }
    }

    /// <summary>Fixes every MHz frequency in the log. Returns how many QSOs changed.</summary>
    public static async Task<int> MigrateAsync(IQsoRepository repo, CancellationToken ct = default)
    {
        var count = 0;
        foreach (var qso in await repo.GetAllAsync())
        {
            ct.ThrowIfCancellationRequested();
            if (QsoFrequencyUnits.LegacyMhzToKhz(qso.Frequency, qso.Band) is not double khz) continue;

            qso.Frequency = khz;
            if (await repo.UpdateAsync(qso.Id, qso)) count++;
        }
        return count;
    }
}
