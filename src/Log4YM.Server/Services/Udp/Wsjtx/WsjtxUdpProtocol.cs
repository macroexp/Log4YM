using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.SignalR;
using Log4YM.Contracts.Events;
using Log4YM.Contracts.Models;
using Log4YM.Server.Hubs;

namespace Log4YM.Server.Services.Udp.Wsjtx;

/// <summary>
/// WSJT-X network protocol (also JTDX and MSHV).
///
/// While a QSO is in progress (Status message with a DX call and Tx enabled) it tells the Log
/// Entry panel, so the callsign is looked up early. When the operator logs the QSO it is saved
/// or sent to Log Entry per <see cref="WsjtxOptions.LogMode"/>.
///
/// Logged QSOs: WSJT-X sends QSOLogged (type 5) and LoggedADIF (type 12) for every QSO; JTDX
/// only sends type 12 when "Enable sending logged QSO ADIF data" is ticked. Type 12 is preferred
/// (full ADIF record). A type 5 is held for <see cref="AdifGracePeriod"/>; if no matching type 12
/// arrives it is converted to ADIF and logged the same way. Each QSO is handled once.
/// </summary>
public partial class WsjtxUdpProtocol : IUdpProtocol
{
    /// <summary>A type 5 arriving this soon after a type 12 for the same call is the same QSO.</summary>
    private static readonly TimeSpan RecentAdifWindow = TimeSpan.FromSeconds(30);

    private readonly IServiceProvider _serviceProvider;
    private readonly IHubContext<LogHub, ILogHubClient> _hub;
    private readonly ILogger<WsjtxUdpProtocol> _logger;

    /// <summary>Type 5 messages waiting for their type 12, by integration|source|call.</summary>
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _pendingQsoLogged = new();
    /// <summary>When a type 12 was last seen, by integration|source|call.</summary>
    private readonly ConcurrentDictionary<string, DateTime> _recentAdif = new();
    /// <summary>Last in-progress QSO sent to clients, by integration|source.</summary>
    private readonly ConcurrentDictionary<string, string> _lastInProgress = new();
    /// <summary>Latest Status per integration|source (for my call and the current DX call).</summary>
    private readonly ConcurrentDictionary<string, WsjtxStatus> _lastStatus = new();
    /// <summary>Reports other stations sent me, by integration|source|their call.</summary>
    private readonly ConcurrentDictionary<string, (string Report, DateTime At)> _reportsReceived = new();

    /// <summary>A report decoded this long before the QSO starts still belongs to it.</summary>
    private static readonly TimeSpan ReportWindow = TimeSpan.FromMinutes(3);

    public WsjtxUdpProtocol(
        IServiceProvider serviceProvider,
        IHubContext<LogHub, ILogHubClient> hub,
        ILogger<WsjtxUdpProtocol> logger)
    {
        _serviceProvider = serviceProvider;
        _hub = hub;
        _logger = logger;
    }

    public UdpIntegrationType Type => UdpIntegrationType.Wsjtx;

    /// <summary>How long a type 5 waits for its type 12 before being logged on its own.</summary>
    internal TimeSpan AdifGracePeriod { get; set; } = TimeSpan.FromSeconds(2);

    public async Task ProcessAsync(IUdpIntegrationContext context, byte[] datagram)
    {
        var message = WsjtxMessageParser.Parse(datagram);
        if (message == null)
        {
            _logger.LogDebug("{Integration}: ignoring non-WSJT-X or truncated datagram ({Length} bytes)",
                context.Config.Name, datagram.Length);
            return;
        }

        switch (message)
        {
            case WsjtxHeartbeat hb:
                context.UpdateStatus(s => s with
                {
                    ClientId = hb.Id,
                    ClientVersion = hb.Version ?? s.ClientVersion,
                    LastMessageUtc = DateTime.UtcNow,
                });
                break;

            case WsjtxClose close:
                _logger.LogInformation("{Integration}: {Id} closed", context.Config.Name, close.Id);
                _lastInProgress.TryRemove(SourceKey(context, close.Id), out _);
                context.UpdateStatus(s => s with { ClientId = null, ClientVersion = null, LastMessageUtc = null });
                await context.PublishStatusAsync();
                break;

            case WsjtxStatus status:
                Heard(context, status.Id);
                _lastStatus[SourceKey(context, status.Id)] = status;
                await HandleStatusAsync(context, status);
                break;

            case WsjtxDecode decode:
                Heard(context, decode.Id);
                await HandleDecodeAsync(context, decode);
                break;

            case WsjtxLoggedAdif adif:
                Heard(context, adif.Id);
                await HandleLoggedAdifMessageAsync(context, adif);
                break;

            case WsjtxQsoLogged logged:
                Heard(context, logged.Id);
                HandleQsoLoggedMessage(context, logged);
                break;

            default:
                Heard(context, message.Id);
                break;
        }
    }

    private static void Heard(IUdpIntegrationContext context, string id) =>
        context.UpdateStatus(s => s with { ClientId = id, LastMessageUtc = DateTime.UtcNow });

    private static string SourceKey(IUdpIntegrationContext context, string sourceId) =>
        $"{context.Config.Id}|{sourceId}";

    private static string QsoKey(IUdpIntegrationContext context, string sourceId, string? call) =>
        $"{SourceKey(context, sourceId)}|{call?.Trim().ToUpperInvariant()}";

    #region QSO in progress

    private async Task HandleStatusAsync(IUdpIntegrationContext context, WsjtxStatus status)
    {
        if (!(context.Config.Wsjtx?.FollowQsoInProgress ?? true)) return;

        var sourceKey = SourceKey(context, status.Id);
        var dxCall = status.DxCall?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(dxCall))
        {
            // DX call cleared: the next QSO starts fresh
            _lastInProgress.TryRemove(sourceKey, out _);
            return;
        }

        // A QSO starts when the operator enables Tx (or is already transmitting) to a DX call
        if (!status.TxEnabled && !status.Transmitting) return;

        _lastInProgress.TryGetValue(sourceKey, out var last);
        // Don't refill the panel for a QSO that was just logged (WSJT-X keeps the DX call)
        if (last == $"LOGGED|{dxCall}") return;

        var frequencyHz = (long)status.DialFrequencyHz + status.TxDf;
        var reportReceived = RecentReportFrom(sourceKey, dxCall);
        var key = $"{dxCall}|{status.DxGrid}|{frequencyHz}|{status.Mode}|{status.Report}|{reportReceived}";
        if (last == key) return;
        _lastInProgress[sourceKey] = key;

        var band = BandHelper.GetBand((long)status.DialFrequencyHz);
        var evt = new WsjtxQsoInProgressEvent(
            IntegrationName: context.Config.Name,
            SourceId: status.Id,
            DxCall: dxCall,
            DxGrid: string.IsNullOrWhiteSpace(status.DxGrid) ? null : status.DxGrid.Trim().ToUpperInvariant(),
            Band: band == "Unknown" ? "" : band,
            Frequency: frequencyHz / 1000.0,
            Mode: status.Mode,
            ReportSent: string.IsNullOrWhiteSpace(status.Report) ? null : status.Report.Trim(),
            Transmitting: status.Transmitting,
            ReportReceived: reportReceived);

        _logger.LogDebug("{Integration}: QSO in progress with {Call}", context.Config.Name, dxCall);
        try
        {
            await _hub.Clients.All.OnWsjtxQsoInProgress(evt);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to broadcast QSO in progress");
        }
    }

    private void MarkLogged(IUdpIntegrationContext context, string sourceId, string? call)
    {
        if (string.IsNullOrWhiteSpace(call)) return;
        var sourceKey = SourceKey(context, sourceId);
        var upper = call.Trim().ToUpperInvariant();
        _lastInProgress[sourceKey] = $"LOGGED|{upper}";
        _reportsReceived.TryRemove($"{sourceKey}|{upper}", out _);
    }

    /// <summary>
    /// The other station's report reaches us in a decode ("W8XYZ K1ABC -12" or "... R-12") long
    /// before the QSO is logged. Remember it, and if that station is the current DX call, update
    /// the QSO in progress.
    /// </summary>
    private async Task HandleDecodeAsync(IUdpIntegrationContext context, WsjtxDecode decode)
    {
        if (!decode.IsNew || !(context.Config.Wsjtx?.FollowQsoInProgress ?? true)) return;

        var sourceKey = SourceKey(context, decode.Id);
        if (!_lastStatus.TryGetValue(sourceKey, out var status)) return;
        if (!TryParseReportToMe(decode.Message, status.DeCall, out var from, out var report)) return;

        _reportsReceived[$"{sourceKey}|{from}"] = (report, DateTime.UtcNow);
        PruneReports();

        if (string.Equals(status.DxCall?.Trim(), from, StringComparison.OrdinalIgnoreCase))
        {
            await HandleStatusAsync(context, status);
        }
    }

    private string? RecentReportFrom(string sourceKey, string call) =>
        _reportsReceived.TryGetValue($"{sourceKey}|{call}", out var r) && DateTime.UtcNow - r.At < ReportWindow
            ? r.Report
            : null;

    private void PruneReports()
    {
        var cutoff = DateTime.UtcNow - ReportWindow;
        foreach (var (key, value) in _reportsReceived)
        {
            if (value.At < cutoff) _reportsReceived.TryRemove(key, out _);
        }
    }

    /// <summary>
    /// Read a signal report sent to <paramref name="myCall"/>: "MYCALL THEIRCALL -12" or
    /// "MYCALL THEIRCALL R+05" (hashed calls in angle brackets are accepted). Returns the sender
    /// and the report as WSJT-X logs it ("-12", "+05").
    /// </summary>
    internal static bool TryParseReportToMe(string? message, string? myCall, out string from, out string report)
    {
        from = report = "";
        if (string.IsNullOrWhiteSpace(message) || string.IsNullOrWhiteSpace(myCall)) return false;

        var parts = message.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 3) return false;

        static string Call(string token) => token.Trim('<', '>').ToUpperInvariant();
        if (Call(parts[0]) != myCall.Trim().ToUpperInvariant()) return false;

        var m = ReportToken().Match(parts[2]);
        if (!m.Success) return false;

        from = Call(parts[1]);
        if (from.Length == 0 || from == "...") return false;
        var value = int.Parse(m.Groups[2].Value);
        report = $"{m.Groups[1].Value}{value:00}";
        return true;
    }

    [GeneratedRegex(@"^R?([+-])(\d{1,2})$")]
    private static partial Regex ReportToken();

    #endregion

    #region Logged QSOs

    private async Task HandleLoggedAdifMessageAsync(IUdpIntegrationContext context, WsjtxLoggedAdif adif)
    {
        var call = WsjtxAdifBuilder.CallOf(adif.AdifText);
        var key = QsoKey(context, adif.Id, call);
        _recentAdif[key] = DateTime.UtcNow;
        if (_pendingQsoLogged.TryRemove(key, out var pending))
        {
            pending.Cancel();
        }
        PruneRecentAdif();

        MarkLogged(context, adif.Id, call);
        await LogAsync(context, adif.Id, adif.AdifText);
    }

    private void HandleQsoLoggedMessage(IUdpIntegrationContext context, WsjtxQsoLogged logged)
    {
        var key = QsoKey(context, logged.Id, logged.DxCall);
        if (_recentAdif.TryGetValue(key, out var seen) && DateTime.UtcNow - seen < RecentAdifWindow)
        {
            return; // the matching type 12 has already been handled
        }

        MarkLogged(context, logged.Id, logged.DxCall);

        var cts = new CancellationTokenSource();
        if (_pendingQsoLogged.TryRemove(key, out var previous)) previous.Cancel();
        _pendingQsoLogged[key] = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(AdifGracePeriod, cts.Token);
            }
            catch (OperationCanceledException)
            {
                return; // type 12 arrived
            }

            if (!_pendingQsoLogged.TryRemove(new KeyValuePair<string, CancellationTokenSource>(key, cts))) return;

            _logger.LogInformation(
                "{Integration}: {Id} sent no ADIF for {Call}; logging from the QSO Logged message " +
                "(in JTDX, tick Settings > Reporting > \"Enable sending logged QSO ADIF data\" for full details)",
                context.Config.Name, logged.Id, logged.DxCall);
            await LogAsync(context, logged.Id, WsjtxAdifBuilder.FromQsoLogged(logged));
        });
    }

    private void PruneRecentAdif()
    {
        var cutoff = DateTime.UtcNow - RecentAdifWindow;
        foreach (var (key, seen) in _recentAdif)
        {
            if (seen < cutoff) _recentAdif.TryRemove(key, out _);
        }
    }

    private async Task LogAsync(IUdpIntegrationContext context, string sourceId, string adifText)
    {
        var logMode = context.Config.Wsjtx?.LogMode ?? WsjtxLogMode.AutoLog;
        try
        {
            using var scope = _serviceProvider.CreateScope();
            var handler = scope.ServiceProvider.GetRequiredService<IWsjtxQsoHandler>();
            var result = await handler.HandleLoggedAdifAsync(context.Config.Name, sourceId, adifText, logMode);

            context.UpdateStatus(s => s with
            {
                LastLoggedCallsign = result.Callsign,
                LastLogResult = result.Outcome.ToString(),
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "{Integration}: failed to handle QSO logged by {Id}", context.Config.Name, sourceId);
            context.UpdateStatus(s => s with { LastLoggedCallsign = null, LastLogResult = "Error" });
        }

        await context.PublishStatusAsync();
    }

    #endregion
}
