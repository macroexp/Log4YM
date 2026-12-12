using System.Buffers.Binary;
using System.Text;
using Log4YM.Server.Services.Udp.Wsjtx;

namespace Log4YM.Server.Tests.Tests.Services.Udp.Wsjtx;

/// <summary>
/// Builds WSJT-X UDP datagrams byte-for-byte the way WSJT-X's NetworkMessage (Qt QDataStream)
/// writes them, so the parser is tested against the wire format rather than its own encoder.
/// </summary>
internal sealed class WsjtxPacketBuilder
{
    private readonly MemoryStream _stream = new();

    public static WsjtxPacketBuilder Message(WsjtxMessageType type, string id = "WSJT-X", uint schema = 3)
    {
        var b = new WsjtxPacketBuilder();
        b.UInt32(WsjtxMessageParser.Magic).UInt32(schema).UInt32((uint)type).Utf8(id);
        return b;
    }

    public WsjtxPacketBuilder UInt32(uint value)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buf, value);
        _stream.Write(buf);
        return this;
    }

    public WsjtxPacketBuilder Int32(int value)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buf, value);
        _stream.Write(buf);
        return this;
    }

    public WsjtxPacketBuilder UInt64(ulong value)
    {
        Span<byte> buf = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(buf, value);
        _stream.Write(buf);
        return this;
    }

    public WsjtxPacketBuilder Int64(long value)
    {
        Span<byte> buf = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(buf, value);
        _stream.Write(buf);
        return this;
    }

    public WsjtxPacketBuilder Double(double value)
    {
        Span<byte> buf = stackalloc byte[8];
        BinaryPrimitives.WriteDoubleBigEndian(buf, value);
        _stream.Write(buf);
        return this;
    }

        public WsjtxPacketBuilder Bool(bool value)
    {
        _stream.WriteByte(value ? (byte)1 : (byte)0);
        return this;
    }

    public WsjtxPacketBuilder Byte(byte value)
    {
        _stream.WriteByte(value);
        return this;
    }

    /// <summary>QByteArray-encoded UTF-8 string; null writes Qt's null marker (0xFFFFFFFF).</summary>
    public WsjtxPacketBuilder Utf8(string? value)
    {
        if (value == null) return UInt32(0xFFFFFFFF);
        var bytes = Encoding.UTF8.GetBytes(value);
        UInt32((uint)bytes.Length);
        _stream.Write(bytes);
        return this;
    }

    /// <summary>QDateTime: Julian day, ms since midnight, timespec (1 = UTC).</summary>
    public WsjtxPacketBuilder QDateTimeUtc(DateTime utc)
    {
        var julianDay = (long)(utc.Date - DateTime.UnixEpoch).TotalDays + 2440588;
        var msecs = (uint)utc.TimeOfDay.TotalMilliseconds;
        return Int64(julianDay).UInt32(msecs).Byte(1);
    }

    public byte[] Build() => _stream.ToArray();

    // ---- Whole messages ----

    public static byte[] Heartbeat(string id = "WSJT-X", string version = "2.7.0", string revision = "abc123") =>
        Message(WsjtxMessageType.Heartbeat, id).UInt32(3).Utf8(version).Utf8(revision).Build();

    public static byte[] Close(string id = "WSJT-X") =>
        Message(WsjtxMessageType.Close, id).Build();

    public static byte[] LoggedAdif(string adif, string id = "WSJT-X") =>
        Message(WsjtxMessageType.LoggedAdif, id).Utf8(adif).Build();

    /// <summary>ADIF exactly as WSJT-X 2.x sends it in a LoggedADIF message (header + one record).</summary>
    public static string WsjtxAdif(
        string call = "K1ABC",
        string mode = "FT8",
        string? submode = null,
        string band = "20m",
        string freqMhz = "14.075123",
        string date = "20261212",
        string timeOn = "201500",
        string grid = "FN42",
        string rstSent = "-10",
        string rstRcvd = "-12")
    {
        static string F(string name, string? value) =>
            value == null ? "" : $"<{name}:{Encoding.UTF8.GetByteCount(value)}>{value} ";

        return "\n<adif_ver:5>3.1.0\n<programid:6>WSJT-X\n<EOH>\n" +
               F("call", call) + F("gridsquare", grid) + F("mode", mode) + F("submode", submode) +
               F("rst_sent", rstSent) + F("rst_rcvd", rstRcvd) +
               F("qso_date", date) + F("time_on", timeOn) +
               F("qso_date_off", date) + F("time_off", timeOn) +
               F("band", band) + F("freq", freqMhz) +
               F("station_callsign", "W8XYZ") + F("my_gridsquare", "EN82") + F("tx_pwr", "50") +
               "<EOR>";
    }
}
