using FluentAssertions;
using Log4YM.Server.Services.Udp.Wsjtx;
using Xunit;

namespace Log4YM.Server.Tests.Tests.Services.Udp.Wsjtx;

[Trait("Category", "Unit")]
public class WsjtxMessageParserTests
{
    #region Header validation

    [Fact]
    public void Parse_WrongMagic_ReturnsNull()
    {
        var packet = WsjtxPacketBuilder.Heartbeat();
        packet[0] ^= 0xFF;

        WsjtxMessageParser.Parse(packet).Should().BeNull();
    }

    [Fact]
    public void Parse_TooShortForHeader_ReturnsNull()
    {
        WsjtxMessageParser.Parse(new byte[] { 0xAD, 0xBC, 0xCB }).Should().BeNull();
    }

    [Fact]
    public void Parse_TruncatedBody_ReturnsNull()
    {
        var packet = WsjtxPacketBuilder.LoggedAdif(WsjtxPacketBuilder.WsjtxAdif());

        WsjtxMessageParser.Parse(packet.AsSpan(0, packet.Length - 10)).Should().BeNull();
    }

    [Fact]
    public void Parse_UnknownType_ReturnsOtherMessageWithId()
    {
        var packet = WsjtxPacketBuilder.Message((WsjtxMessageType)99, "JTDX").Build();

        var message = WsjtxMessageParser.Parse(packet);

        message.Should().BeOfType<WsjtxOtherMessage>();
        message!.Id.Should().Be("JTDX");
        message.Type.Should().Be((WsjtxMessageType)99);
    }

    [Fact]
    public void Parse_NullId_ReturnsEmptyId()
    {
        var packet = WsjtxPacketBuilder.Message(WsjtxMessageType.Close, id: null!).Build();

        WsjtxMessageParser.Parse(packet)!.Id.Should().BeEmpty();
    }

    #endregion

    #region Heartbeat / Close

    [Fact]
    public void Parse_Heartbeat_ReadsVersion()
    {
        var message = WsjtxMessageParser.Parse(WsjtxPacketBuilder.Heartbeat("WSJT-X", "2.7.0", "r1"));

        var hb = message.Should().BeOfType<WsjtxHeartbeat>().Subject;
        hb.Id.Should().Be("WSJT-X");
        hb.Schema.Should().Be(3);
        hb.MaxSchema.Should().Be(3);
        hb.Version.Should().Be("2.7.0");
        hb.Revision.Should().Be("r1");
    }

    [Fact]
    public void Parse_HeartbeatWithoutVersion_StillParses()
    {
        // Very old senders stop after the max schema number
        var packet = WsjtxPacketBuilder.Message(WsjtxMessageType.Heartbeat, "MSHV", schema: 2).UInt32(2).Build();

        var hb = WsjtxMessageParser.Parse(packet).Should().BeOfType<WsjtxHeartbeat>().Subject;
        hb.Version.Should().BeNull();
        hb.Schema.Should().Be(2);
    }

    [Fact]
    public void Parse_Close_ReturnsClose()
    {
        WsjtxMessageParser.Parse(WsjtxPacketBuilder.Close("WSJT-X - rig2"))
            .Should().BeOfType<WsjtxClose>()
            .Which.Id.Should().Be("WSJT-X - rig2");
    }

    #endregion

    #region Status

    private static WsjtxPacketBuilder StatusPrefix() =>
        WsjtxPacketBuilder.Message(WsjtxMessageType.Status)
            .UInt64(14_074_000)
            .Utf8("FT8")
            .Utf8("K1ABC")
            .Utf8("-10")
            .Utf8("FT8")
            .Bool(true)
            .Bool(false)
            .Bool(true);

    [Fact]
    public void Parse_FullStatus_ReadsFields()
    {
        var packet = StatusPrefix()
            .UInt32(1500).UInt32(1200)
            .Utf8("W8XYZ").Utf8("EN82").Utf8("FN42")
            .Bool(false).Utf8(null).Bool(false).Byte(0).UInt32(10).UInt32(15).Utf8("Default").Utf8("K1ABC W8XYZ EN82")
            .Build();

        var status = WsjtxMessageParser.Parse(packet).Should().BeOfType<WsjtxStatus>().Subject;
        status.DialFrequencyHz.Should().Be(14_074_000UL);
        status.Mode.Should().Be("FT8");
        status.DxCall.Should().Be("K1ABC");
        status.TxEnabled.Should().BeTrue();
        status.Transmitting.Should().BeFalse();
        status.Decoding.Should().BeTrue();
        status.TxDf.Should().Be(1200);
        status.DeCall.Should().Be("W8XYZ");
        status.DeGrid.Should().Be("EN82");
        status.DxGrid.Should().Be("FN42");
    }

    [Fact]
    public void Parse_OldShortStatus_ParsesWithoutOptionalFields()
    {
        // Older senders end the Status message after the "decoding" flag
        var status = WsjtxMessageParser.Parse(StatusPrefix().Build())
            .Should().BeOfType<WsjtxStatus>().Subject;

        status.DxCall.Should().Be("K1ABC");
        status.DeCall.Should().BeNull();
        status.DxGrid.Should().BeNull();
    }

    #endregion

    #region Decode

    [Fact]
    public void Parse_Decode_ReadsMessage()
    {
        var packet = WsjtxPacketBuilder.Message(WsjtxMessageType.Decode, "JTDX")
            .Bool(true).UInt32(72_015_000).Int32(-12).Double(0.3).UInt32(1450)
            .Utf8("~").Utf8("W8XYZ K1ABC R-12").Bool(false).Bool(false)
            .Build();

        var decode = WsjtxMessageParser.Parse(packet).Should().BeOfType<WsjtxDecode>().Subject;
        decode.Id.Should().Be("JTDX");
        decode.IsNew.Should().BeTrue();
        decode.Snr.Should().Be(-12);
        decode.DeltaTime.Should().BeApproximately(0.3, 1e-9);
        decode.DeltaFrequency.Should().Be(1450);
        decode.Mode.Should().Be("~");
        decode.Message.Should().Be("W8XYZ K1ABC R-12");
    }

    [Fact]
    public void Parse_Decode_WithoutTrailingFlags_StillParses()
    {
        var packet = WsjtxPacketBuilder.Message(WsjtxMessageType.Decode)
            .Bool(false).UInt32(0).Int32(5).Double(-0.1).UInt32(900).Utf8("~").Utf8("CQ K1ABC FN42")
            .Build();

        WsjtxMessageParser.Parse(packet).Should().BeOfType<WsjtxDecode>()
            .Which.Message.Should().Be("CQ K1ABC FN42");
    }

    #endregion

    #region QSO Logged (type 5)

    [Fact]
    public void Parse_QsoLogged_ReadsFieldsAndUtcTimes()
    {
        var timeOn = new DateTime(2026, 12, 12, 20, 15, 0, DateTimeKind.Utc);
        var timeOff = timeOn.AddSeconds(75);
        var packet = WsjtxPacketBuilder.Message(WsjtxMessageType.QsoLogged)
            .QDateTimeUtc(timeOff)
            .Utf8("K1ABC").Utf8("FN42")
            .UInt64(14_075_123)
            .Utf8("FT8").Utf8("-10").Utf8("-12").Utf8("50").Utf8("tnx").Utf8("Bob")
            .QDateTimeUtc(timeOn)
            .Build();

        var logged = WsjtxMessageParser.Parse(packet).Should().BeOfType<WsjtxQsoLogged>().Subject;
        logged.DxCall.Should().Be("K1ABC");
        logged.DxGrid.Should().Be("FN42");
        logged.TxFrequencyHz.Should().Be(14_075_123UL);
        logged.ReportSent.Should().Be("-10");
        logged.ReportReceived.Should().Be("-12");
        logged.Name.Should().Be("Bob");
        logged.TimeOn.Should().Be(timeOn);
        logged.TimeOff.Should().Be(timeOff);
    }

    [Fact]
    public void Parse_QsoLogged_JtdxTrailingFields()
    {
        // JTDX 2.2 ends after operator, my call and my grid
        var packet = WsjtxPacketBuilder.Message(WsjtxMessageType.QsoLogged, "JTDX")
            .QDateTimeUtc(DateTime.UtcNow).Utf8("K1ABC").Utf8("FN42").UInt64(14_075_123)
            .Utf8("FT8").Utf8("-10").Utf8("-12").Utf8("50").Utf8("").Utf8("").QDateTimeUtc(DateTime.UtcNow)
            .Utf8("W8XYZ").Utf8("W8XYZ").Utf8("EN82")
            .Build();

        var logged = WsjtxMessageParser.Parse(packet).Should().BeOfType<WsjtxQsoLogged>().Subject;
        logged.OperatorCall.Should().Be("W8XYZ");
        logged.MyCall.Should().Be("W8XYZ");
        logged.MyGrid.Should().Be("EN82");
        logged.ExchangeSent.Should().BeNull();
        logged.PropagationMode.Should().BeNull();
    }

    [Fact]
    public void Parse_QsoLogged_WsjtxAllFields()
    {
        var packet = WsjtxPacketBuilder.Message(WsjtxMessageType.QsoLogged)
            .QDateTimeUtc(DateTime.UtcNow).Utf8("K1ABC").Utf8("FN42").UInt64(14_075_123)
            .Utf8("FT8").Utf8("-10").Utf8("-12").Utf8("50").Utf8("").Utf8("").QDateTimeUtc(DateTime.UtcNow)
            .Utf8("W8XYZ").Utf8("W8XYZ").Utf8("EN82").Utf8("599 001").Utf8("599 042").Utf8("TR")
            .Build();

        var logged = WsjtxMessageParser.Parse(packet).Should().BeOfType<WsjtxQsoLogged>().Subject;
        logged.ExchangeSent.Should().Be("599 001");
        logged.ExchangeReceived.Should().Be("599 042");
        logged.PropagationMode.Should().Be("TR");
    }

    #endregion

    #region Logged ADIF (type 12)

    [Fact]
    public void Parse_LoggedAdif_ReturnsAdifText()
    {
        var adif = WsjtxPacketBuilder.WsjtxAdif(call: "DL1ABC");

        var message = WsjtxMessageParser.Parse(WsjtxPacketBuilder.LoggedAdif(adif, "JTDX"));

        var logged = message.Should().BeOfType<WsjtxLoggedAdif>().Subject;
        logged.Id.Should().Be("JTDX");
        logged.AdifText.Should().Be(adif);
    }

    [Fact]
    public void Parse_LoggedAdif_DecodesUtf8()
    {
        var adif = "<call:5>SM5AB <name:6>Åsa Ö <EOR>";

        WsjtxMessageParser.Parse(WsjtxPacketBuilder.LoggedAdif(adif))
            .Should().BeOfType<WsjtxLoggedAdif>()
            .Which.AdifText.Should().Be(adif);
    }

    #endregion

    #region Qt date/time conversion

    [Fact]
    public void FromQt_J2000_IsFirstOfJanuary2000()
    {
        // JD 2451545 is 2000-01-01
        WsjtxMessageParser.FromQt(2451545, 0)
            .Should().Be(new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void FromQt_AddsMillisecondsSinceMidnight()
    {
        WsjtxMessageParser.FromQt(2451545, 45_296_789)
            .Should().Be(new DateTime(2000, 1, 1, 12, 34, 56, 789, DateTimeKind.Utc));
    }

    [Fact]
    public void Parse_QDateTimeWithUtcOffset_ConvertsToUtc()
    {
        // timespec 2 = OffsetFromUTC, followed by the offset in seconds. 12:00 at UTC+2 is 10:00 UTC.
        var packet = WsjtxPacketBuilder.Message(WsjtxMessageType.QsoLogged)
            .Int64(2451545).UInt32(12 * 3600 * 1000).Byte(2).Int32(7200)
            .Utf8("K1ABC").Utf8("").UInt64(0).Utf8("FT8").Utf8("").Utf8("").Utf8("").Utf8("").Utf8("")
            .Int64(2451545).UInt32(12 * 3600 * 1000).Byte(1)
            .Build();

        var logged = WsjtxMessageParser.Parse(packet).Should().BeOfType<WsjtxQsoLogged>().Subject;
        logged.TimeOff.Should().Be(new DateTime(2000, 1, 1, 10, 0, 0, DateTimeKind.Utc));
        logged.TimeOn.Should().Be(new DateTime(2000, 1, 1, 12, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void Parse_InvalidQDateTime_IsNull()
    {
        var packet = WsjtxPacketBuilder.Message(WsjtxMessageType.QsoLogged)
            .Int64(0).UInt32(0xFFFFFFFF).Byte(1)
            .Utf8("K1ABC").Utf8("").UInt64(0).Utf8("FT8").Utf8("").Utf8("").Utf8("").Utf8("").Utf8("")
            .Int64(0).UInt32(0xFFFFFFFF).Byte(1)
            .Build();

        var logged = WsjtxMessageParser.Parse(packet).Should().BeOfType<WsjtxQsoLogged>().Subject;
        logged.TimeOn.Should().BeNull();
        logged.TimeOff.Should().BeNull();
    }

    #endregion
}
