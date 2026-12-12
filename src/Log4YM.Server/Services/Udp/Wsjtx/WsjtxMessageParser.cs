using System.Buffers.Binary;
using System.Text;

namespace Log4YM.Server.Services.Udp.Wsjtx;

/// <summary>
/// Message types defined by WSJT-X's NetworkMessage.hpp. JTDX and MSHV use the same protocol.
/// </summary>
public enum WsjtxMessageType : uint
{
    Heartbeat = 0,
    Status = 1,
    Decode = 2,
    Clear = 3,
    Reply = 4,
    QsoLogged = 5,
    Close = 6,
    Replay = 7,
    HaltTx = 8,
    FreeText = 9,
    WsprDecode = 10,
    Location = 11,
    LoggedAdif = 12,
    HighlightCallsign = 13,
    SwitchConfiguration = 14,
    Configure = 15
}

/// <summary>Base for every decoded datagram. <see cref="Id"/> is the sending instance's name, e.g. "WSJT-X".</summary>
public abstract record WsjtxMessage(WsjtxMessageType Type, uint Schema, string Id);

public record WsjtxHeartbeat(uint Schema, string Id, uint MaxSchema, string? Version, string? Revision)
    : WsjtxMessage(WsjtxMessageType.Heartbeat, Schema, Id);

public record WsjtxStatus(
    uint Schema,
    string Id,
    ulong DialFrequencyHz,
    string? Mode,
    string? DxCall,
    string? Report,
    string? TxMode,
    bool TxEnabled,
    bool Transmitting,
    bool Decoding,
    uint TxDf,
    string? DeCall,
    string? DeGrid,
    string? DxGrid)
    : WsjtxMessage(WsjtxMessageType.Status, Schema, Id);

public record WsjtxQsoLogged(
    uint Schema,
    string Id,
    DateTime? TimeOff,
    string? DxCall,
    string? DxGrid,
    ulong TxFrequencyHz,
    string? Mode,
    string? ReportSent,
    string? ReportReceived,
    string? TxPower,
    string? Comments,
    string? Name,
    DateTime? TimeOn,
    string? OperatorCall = null,
    string? MyCall = null,
    string? MyGrid = null,
    string? ExchangeSent = null,
    string? ExchangeReceived = null,
    string? PropagationMode = null)
    : WsjtxMessage(WsjtxMessageType.QsoLogged, Schema, Id);

/// <summary>A decoded message (FT8 etc.). <see cref="Message"/> is the text, e.g. "W8XYZ K1ABC -12".</summary>
public record WsjtxDecode(
    uint Schema,
    string Id,
    bool IsNew,
    uint TimeMs,
    int Snr,
    double DeltaTime,
    uint DeltaFrequency,
    string? Mode,
    string? Message,
    bool LowConfidence)
    : WsjtxMessage(WsjtxMessageType.Decode, Schema, Id);

public record WsjtxClose(uint Schema, string Id)
    : WsjtxMessage(WsjtxMessageType.Close, Schema, Id);

public record WsjtxLoggedAdif(uint Schema, string Id, string AdifText)
    : WsjtxMessage(WsjtxMessageType.LoggedAdif, Schema, Id);

/// <summary>A well-formed datagram of a type Log4YM does not act on.</summary>
public record WsjtxOtherMessage(WsjtxMessageType Type, uint Schema, string Id)
    : WsjtxMessage(Type, Schema, Id);

/// <summary>
/// Decodes WSJT-X UDP datagrams. The format is a Qt QDataStream: big-endian integers,
/// "utf8" strings as a quint32 byte length (0xFFFFFFFF = null) followed by UTF-8 bytes,
/// and QDateTime as qint64 Julian day + quint32 ms since midnight + quint8 timespec
/// (+ qint32 offset seconds when timespec is 2).
/// </summary>
public static class WsjtxMessageParser
{
    public const uint Magic = 0xADBCCBDA;

    /// <summary>Unix epoch (1970-01-01) as a Julian day number.</summary>
    private const long UnixEpochJulianDay = 2440588;

    /// <summary>
    /// Decode one datagram. Returns null when it is not a WSJT-X message or is truncated
    /// before the fields Log4YM needs. Fields added in later schema versions are optional:
    /// a shorter packet from an older JTDX/MSHV still decodes.
    /// </summary>
    public static WsjtxMessage? Parse(ReadOnlySpan<byte> data)
    {
        var r = new Reader(data);
        try
        {
            if (r.UInt32() != Magic) return null;
            var schema = r.UInt32();
            var type = (WsjtxMessageType)r.UInt32();
            var id = r.Utf8() ?? string.Empty;

            return type switch
            {
                WsjtxMessageType.Heartbeat => new WsjtxHeartbeat(
                    schema, id,
                    MaxSchema: r.UInt32(),
                    Version: r.OptionalUtf8(),
                    Revision: r.OptionalUtf8()),

                WsjtxMessageType.Status => ParseStatus(ref r, schema, id),

                WsjtxMessageType.QsoLogged => new WsjtxQsoLogged(
                    schema, id,
                    TimeOff: r.QDateTime(),
                    DxCall: r.Utf8(),
                    DxGrid: r.Utf8(),
                    TxFrequencyHz: r.UInt64(),
                    Mode: r.Utf8(),
                    ReportSent: r.Utf8(),
                    ReportReceived: r.Utf8(),
                    TxPower: r.Utf8(),
                    Comments: r.Utf8(),
                    Name: r.Utf8(),
                    TimeOn: r.QDateTime(),
                    // Added in later versions; JTDX stops after my grid
                    OperatorCall: r.OptionalUtf8(),
                    MyCall: r.OptionalUtf8(),
                    MyGrid: r.OptionalUtf8(),
                    ExchangeSent: r.OptionalUtf8(),
                    ExchangeReceived: r.OptionalUtf8(),
                    PropagationMode: r.OptionalUtf8()),

                WsjtxMessageType.Decode => new WsjtxDecode(
                    schema, id,
                    IsNew: r.Bool(),
                    TimeMs: r.UInt32(),
                    Snr: r.Int32(),
                    // Qt writes float and double as 8 bytes by default, so JTDX's float matches WSJT-X
                    DeltaTime: r.Double(),
                    DeltaFrequency: r.UInt32(),
                    Mode: r.Utf8(),
                    Message: r.Utf8(),
                    LowConfidence: r.Remaining > 0 && r.Bool()),

                WsjtxMessageType.Close => new WsjtxClose(schema, id),

                WsjtxMessageType.LoggedAdif => new WsjtxLoggedAdif(schema, id, r.Utf8() ?? string.Empty),

                _ => new WsjtxOtherMessage(type, schema, id),
            };
        }
        catch (EndOfStreamException)
        {
            return null;
        }
    }

    private static WsjtxStatus ParseStatus(ref Reader r, uint schema, string id)
    {
        var dial = r.UInt64();
        var mode = r.Utf8();
        var dxCall = r.Utf8();
        var report = r.Utf8();
        var txMode = r.Utf8();
        var txEnabled = r.Bool();
        var transmitting = r.Bool();
        var decoding = r.Bool();

        // Everything after "decoding" was added over time; read it only if present.
        string? deCall = null, deGrid = null, dxGrid = null;
        uint txDf = 0;
        if (r.Remaining > 0)
        {
            r.UInt32(); // Rx DF
            txDf = r.UInt32();
            deCall = r.OptionalUtf8();
            deGrid = r.OptionalUtf8();
            dxGrid = r.OptionalUtf8();
        }

        return new WsjtxStatus(schema, id, dial, mode, dxCall, report, txMode,
            txEnabled, transmitting, decoding, txDf, deCall, deGrid, dxGrid);
    }

    /// <summary>Convert a Qt Julian day + ms-since-midnight pair to UTC.</summary>
    internal static DateTime FromQt(long julianDay, uint msecsSinceMidnight, int offsetSeconds = 0) =>
        DateTime.UnixEpoch
            .AddDays(julianDay - UnixEpochJulianDay)
            .AddMilliseconds(msecsSinceMidnight)
            .AddSeconds(-offsetSeconds);

    private ref struct Reader
    {
        private readonly ReadOnlySpan<byte> _data;
        private int _pos;

        public Reader(ReadOnlySpan<byte> data)
        {
            _data = data;
            _pos = 0;
        }

        public int Remaining => _data.Length - _pos;

        private ReadOnlySpan<byte> Take(int count)
        {
            if (count < 0 || count > Remaining) throw new EndOfStreamException();
            var slice = _data.Slice(_pos, count);
            _pos += count;
            return slice;
        }

        public uint UInt32() => BinaryPrimitives.ReadUInt32BigEndian(Take(4));
        public int Int32() => BinaryPrimitives.ReadInt32BigEndian(Take(4));
        public ulong UInt64() => BinaryPrimitives.ReadUInt64BigEndian(Take(8));
        public long Int64() => BinaryPrimitives.ReadInt64BigEndian(Take(8));
        public double Double() => BinaryPrimitives.ReadDoubleBigEndian(Take(8));
        public bool Bool() => Take(1)[0] != 0;
        public byte Byte() => Take(1)[0];

        public string? Utf8()
        {
            var length = UInt32();
            if (length == 0xFFFFFFFF) return null;
            if (length > int.MaxValue) throw new EndOfStreamException();
            return Encoding.UTF8.GetString(Take((int)length));
        }

        public string? OptionalUtf8() => Remaining >= 4 ? Utf8() : null;

        public DateTime? QDateTime()
        {
            var julianDay = Int64();
            var msecs = UInt32();
            var timeSpec = Byte();
            var offset = timeSpec == 2 ? Int32() : 0;

            // Qt writes an invalid QDateTime as Julian day 0 (or the "null" sentinel) and ms 0xFFFFFFFF.
            if (julianDay <= 0 || msecs == 0xFFFFFFFF) return null;
            return FromQt(julianDay, msecs, offset);
        }
    }
}
