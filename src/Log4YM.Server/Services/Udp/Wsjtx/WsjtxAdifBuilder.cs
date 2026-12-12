using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Log4YM.Server.Services.Udp.Wsjtx;

/// <summary>
/// Builds an ADIF record from a QSO Logged (type 5) message, for senders that don't send
/// LoggedADIF (type 12) — JTDX does not unless "Enable sending logged QSO ADIF data" is
/// ticked. The result goes through the same ADIF import path as type 12.
/// </summary>
public static partial class WsjtxAdifBuilder
{
    public static string FromQsoLogged(WsjtxQsoLogged qso)
    {
        var timeOn = qso.TimeOn ?? qso.TimeOff ?? DateTime.UtcNow;
        var timeOff = qso.TimeOff ?? timeOn;
        var sb = new StringBuilder();

        Field(sb, "call", qso.DxCall);
        Field(sb, "gridsquare", qso.DxGrid);
        Field(sb, "mode", qso.Mode);
        Field(sb, "rst_sent", qso.ReportSent);
        Field(sb, "rst_rcvd", qso.ReportReceived);
        Field(sb, "qso_date", timeOn.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
        Field(sb, "time_on", timeOn.ToString("HHmmss", CultureInfo.InvariantCulture));
        Field(sb, "qso_date_off", timeOff.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
        Field(sb, "time_off", timeOff.ToString("HHmmss", CultureInfo.InvariantCulture));
        if (qso.TxFrequencyHz > 0)
        {
            var band = BandHelper.GetBand((long)qso.TxFrequencyHz);
            if (band != "Unknown") Field(sb, "band", band);
            Field(sb, "freq", (qso.TxFrequencyHz / 1_000_000.0).ToString("0.000000", CultureInfo.InvariantCulture));
        }
        Field(sb, "tx_pwr", qso.TxPower);
        Field(sb, "comment", qso.Comments);
        Field(sb, "name", qso.Name);
        Field(sb, "operator", qso.OperatorCall);
        Field(sb, "station_callsign", qso.MyCall);
        Field(sb, "my_gridsquare", qso.MyGrid);
        Field(sb, "stx_string", qso.ExchangeSent);
        Field(sb, "srx_string", qso.ExchangeReceived);
        Field(sb, "prop_mode", qso.PropagationMode);
        sb.Append("<eor>");
        return sb.ToString();
    }

    /// <summary>The CALL field of an ADIF record, or null.</summary>
    public static string? CallOf(string adif)
    {
        var m = CallField().Match(adif);
        if (!m.Success) return null;
        var length = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        var start = m.Index + m.Length;
        if (start + length > adif.Length) return null;
        var call = adif.Substring(start, length).Trim();
        return call.Length == 0 ? null : call.ToUpperInvariant();
    }

    private static void Field(StringBuilder sb, string name, string? value)
    {
        value = value?.Trim();
        if (string.IsNullOrEmpty(value)) return;
        // Log4YM's ADIF parser counts characters, so use the character length
        sb.Append('<').Append(name).Append(':').Append(value.Length).Append('>').Append(value).Append(' ');
    }

    [GeneratedRegex(@"<call:(\d+)(?::\w)?>", RegexOptions.IgnoreCase)]
    private static partial Regex CallField();
}
