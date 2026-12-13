using Microsoft.AspNetCore.SignalR;
using Log4YM.Contracts.Events;
using Log4YM.Contracts.Models;
using Log4YM.Server.Hubs;
using Log4YM.Server.Services;

namespace Log4YM.Server.Services.Udp.Wsjtx;

public enum WsjtxLogOutcome
{
    Logged,
    Duplicate,
    Prefilled,
    Invalid
}

public record WsjtxLogResult(WsjtxLogOutcome Outcome, string? Callsign, string? QsoId = null);

public interface IWsjtxQsoHandler
{
    /// <summary>
    /// Handle a LoggedADIF message: save the QSO (AutoLog) or send it to the Log Entry
    /// panel (Prefill).
    /// </summary>
    Task<WsjtxLogResult> HandleLoggedAdifAsync(string integrationName, string sourceId, string adifText, WsjtxLogMode mode);
}

/// <summary>
/// Turns the ADIF record WSJT-X sends when the operator logs a QSO into a Log4YM QSO,
/// reusing the ADIF importer so fields, DXCC lookup and extra-field handling match imports.
/// </summary>
public class WsjtxQsoHandler : IWsjtxQsoHandler
{
    /// <summary>
    /// A QSO with the same call, band and mode starting this close to an existing one is
    /// treated as the same contact (covers duplicate datagrams, multicast + forwarding, and
    /// the operator also logging it by hand).
    /// </summary>
    public static readonly TimeSpan DuplicateWindow = TimeSpan.FromMinutes(2);

    private readonly IAdifService _adifService;
    private readonly IQsoService _qsoService;
    private readonly IHubContext<LogHub, ILogHubClient> _hub;
    private readonly ILogger<WsjtxQsoHandler> _logger;

    public WsjtxQsoHandler(
        IAdifService adifService,
        IQsoService qsoService,
        IHubContext<LogHub, ILogHubClient> hub,
        ILogger<WsjtxQsoHandler> logger)
    {
        _adifService = adifService;
        _qsoService = qsoService;
        _hub = hub;
        _logger = logger;
    }

    public async Task<WsjtxLogResult> HandleLoggedAdifAsync(string integrationName, string sourceId, string adifText, WsjtxLogMode mode)
    {
        var qso = _adifService.ParseAdif(adifText).FirstOrDefault();
        if (qso is null)
        {
            _logger.LogWarning("Ignoring WSJT-X logged ADIF from {Source}: no valid QSO record", sourceId);
            return new WsjtxLogResult(WsjtxLogOutcome.Invalid, null);
        }

        if (mode == WsjtxLogMode.Prefill)
        {
            await _hub.Clients.All.OnWsjtxQsoPrefill(ToPrefillEvent(integrationName, sourceId, qso));
            _logger.LogInformation("WSJT-X QSO with {Call} sent to Log Entry for review", qso.Callsign);
            return new WsjtxLogResult(WsjtxLogOutcome.Prefilled, qso.Callsign);
        }

        var duplicate = await _qsoService.FindDuplicateAsync(qso, DuplicateWindow);
        if (duplicate is not null)
        {
            _logger.LogInformation(
                "Skipping WSJT-X QSO with {Call} on {Band} {Mode}: already logged (id {Id})",
                qso.Callsign, qso.Band, qso.Mode, duplicate.Id);
            return new WsjtxLogResult(WsjtxLogOutcome.Duplicate, qso.Callsign, duplicate.Id);
        }

        // QsoService completes it (country, QRZ details) exactly as it does a save from the panel
        var created = await _qsoService.CreateFromQsoAsync(qso);
        _logger.LogInformation("Logged WSJT-X QSO with {Call} on {Band} {Mode} from {Source}",
            created.Callsign, created.Band, created.Mode, sourceId);
        return new WsjtxLogResult(WsjtxLogOutcome.Logged, created.Callsign, created.Id);
    }

    internal static WsjtxQsoPrefillEvent ToPrefillEvent(string integrationName, string sourceId, Qso qso) => new(
        IntegrationName: integrationName,
        SourceId: sourceId,
        Callsign: qso.Callsign,
        QsoDate: qso.QsoDate,
        TimeOn: qso.TimeOn,
        Band: qso.Band,
        // The Log Entry panel has no submode field, so show FT4 rather than MFSK.
        Mode: QsoService.EffectiveMode(qso),
        Frequency: qso.Frequency,
        RstSent: qso.RstSent,
        RstRcvd: qso.RstRcvd,
        Name: qso.Name,
        Grid: qso.Grid,
        Comment: qso.Comment);
}
