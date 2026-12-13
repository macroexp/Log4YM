using Log4YM.Contracts.Models;

namespace Log4YM.Server.Services;

/// <summary>
/// Fills in what a QSO being saved is missing, the same way whichever path saves it (the Log
/// Entry panel or a WSJT-X auto-log): country and continent from cty.dat, then the station's QRZ
/// details. Only empty fields are filled; what the operator or the sending program supplied is
/// never overwritten.
/// </summary>
public interface IQsoCompletionService
{
    Task CompleteAsync(Qso qso);
}

public class QsoCompletionService : IQsoCompletionService
{
    private readonly ICallsignLookupService _lookup;
    private readonly ILogger<QsoCompletionService> _logger;

    public QsoCompletionService(ICallsignLookupService lookup, ILogger<QsoCompletionService> logger)
    {
        _lookup = lookup;
        _logger = logger;
    }

    /// <summary>Longest a save waits for QRZ before going ahead without its details.</summary>
    internal TimeSpan QrzTimeout { get; set; } = TimeSpan.FromSeconds(5);

    public async Task CompleteAsync(Qso qso)
    {
        ApplyCty(qso);

        try
        {
            var lookup = _lookup.LookupAsync(qso.Callsign);
            if (await Task.WhenAny(lookup, Task.Delay(QrzTimeout)) != lookup)
            {
                _logger.LogWarning("QRZ lookup for {Call} took longer than {Seconds}s; saving without it",
                    qso.Callsign, QrzTimeout.TotalSeconds);
                return;
            }

            var info = await lookup;
            if (info != null) ApplyQrz(qso, info);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "QRZ lookup for {Call} failed; saving without it", qso.Callsign);
        }
    }

    /// <summary>Country and continent from the callsign prefix, when missing.</summary>
    internal static void ApplyCty(Qso qso)
    {
        qso.Station ??= new StationInfo();
        var station = qso.Station;
        if (!string.IsNullOrWhiteSpace(qso.Country ?? station.Country) &&
            !string.IsNullOrWhiteSpace(qso.Continent ?? station.Continent))
        {
            return;
        }

        var (country, continent) = CtyService.GetCountryFromCallsign(qso.Callsign);
        if (string.IsNullOrWhiteSpace(qso.Country ?? station.Country) && !string.IsNullOrWhiteSpace(country))
        {
            qso.Country = country;
            station.Country = country;
        }
        if (string.IsNullOrWhiteSpace(qso.Continent ?? station.Continent) && !string.IsNullOrWhiteSpace(continent))
        {
            qso.Continent = continent;
            station.Continent = continent;
        }
    }

    /// <summary>
    /// Fill empty fields from the station's QRZ record. The location follows the map's rule: QRZ
    /// coordinates only if they fall inside the grid worked, otherwise that grid's centre.
    /// </summary>
    internal static void ApplyQrz(Qso qso, QrzCallsignInfo info)
    {
        qso.Station ??= new StationInfo();
        var station = qso.Station;

        var name = FullName(info.FirstName, info.Name);
        if (string.IsNullOrWhiteSpace(qso.Name) && string.IsNullOrWhiteSpace(station.Name) && name != null)
        {
            qso.Name = name;
            station.Name = name;
        }

        if (string.IsNullOrWhiteSpace(qso.Grid) && string.IsNullOrWhiteSpace(station.Grid) && !string.IsNullOrWhiteSpace(info.Grid))
        {
            qso.Grid = info.Grid;
            station.Grid = info.Grid;
        }

        if (string.IsNullOrWhiteSpace(station.Qth) && !string.IsNullOrWhiteSpace(info.City)) station.Qth = info.City;
        if (string.IsNullOrWhiteSpace(station.State) && !string.IsNullOrWhiteSpace(info.State)) station.State = info.State;
        station.CqZone ??= info.CqZone;
        station.ItuZone ??= info.ItuZone;
        station.Dxcc ??= info.Dxcc;
        qso.Dxcc ??= info.Dxcc;
        if (string.IsNullOrWhiteSpace(qso.Country) && string.IsNullOrWhiteSpace(station.Country) && !string.IsNullOrWhiteSpace(info.Country))
        {
            qso.Country = info.Country;
            station.Country = info.Country;
        }

        if (!station.Latitude.HasValue || !station.Longitude.HasValue)
        {
            var (_, lat, lon) = CallsignLocator.Resolve(info.Latitude, info.Longitude, info.Grid, qso.Grid ?? station.Grid);
            station.Latitude = lat;
            station.Longitude = lon;
        }
    }

    private static string? FullName(string? first, string? last)
    {
        var parts = new[] { first, last }.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()).ToArray();
        return parts.Length == 0 ? null : string.Join(' ', parts);
    }
}
