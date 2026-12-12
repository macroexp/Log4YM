using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Log4YM.Server.Core.Database;
using Log4YM.Server.Hubs;
using Log4YM.Server.Services;
using Log4YM.Server.Services.Udp.Wsjtx;
using Xunit;

namespace Log4YM.Server.Tests.Tests.Services.Udp.Wsjtx;

[Trait("Category", "Unit")]
public class WsjtxAdifBuilderTests
{
    private static readonly DateTime TimeOn = new(2026, 12, 12, 20, 15, 0, DateTimeKind.Utc);

    private readonly AdifService _adif = new(
        new Mock<IQsoRepository>().Object,
        new Mock<ISettingsRepository>().Object,
        new Mock<IHubContext<LogHub, ILogHubClient>>().Object,
        NullLogger<AdifService>.Instance);

    private static WsjtxQsoLogged Logged(string? name = null, DateTime? timeOn = null, ulong freq = 14_075_123) => new(
        Schema: 2, Id: "JTDX",
        TimeOff: TimeOn.AddSeconds(75), DxCall: "K1ABC", DxGrid: "FN42", TxFrequencyHz: freq,
        Mode: "FT8", ReportSent: "-10", ReportReceived: "-12", TxPower: "50", Comments: "tnx", Name: name,
        TimeOn: timeOn ?? TimeOn, OperatorCall: "W8XYZ", MyCall: "W8XYZ", MyGrid: "EN82");

    [Fact]
    public void FromQsoLogged_ParsesBackToTheSameQso()
    {
        var qso = _adif.ParseAdif(WsjtxAdifBuilder.FromQsoLogged(Logged())).Single();

        qso.Callsign.Should().Be("K1ABC");
        qso.Grid.Should().Be("FN42");
        qso.Band.Should().Be("20m");
        qso.Mode.Should().Be("FT8");
        qso.Frequency.Should().BeApproximately(14075.123, 0.0001);
        qso.RstSent.Should().Be("-10");
        qso.RstRcvd.Should().Be("-12");
        qso.Comment.Should().Be("tnx");
        qso.TimeOn.Should().Be("201500");
        qso.TimeOff.Should().Be("201615");
        qso.QsoDate.Should().Be(TimeOn);
        qso.AdifExtra!["station_callsign"].AsString.Should().Be("W8XYZ");
        qso.AdifExtra["my_gridsquare"].AsString.Should().Be("EN82");
        qso.AdifExtra["tx_pwr"].AsString.Should().Be("50");
    }

    [Fact]
    public void FromQsoLogged_KeepsNonAsciiNames()
    {
        var qso = _adif.ParseAdif(WsjtxAdifBuilder.FromQsoLogged(Logged(name: "Åsa Öberg"))).Single();

        qso.Name.Should().Be("Åsa Öberg");
    }

    [Fact]
    public void FromQsoLogged_NoTimeOn_UsesTimeOff()
    {
        var logged = Logged() with { TimeOn = null };

        var qso = _adif.ParseAdif(WsjtxAdifBuilder.FromQsoLogged(logged)).Single();

        qso.TimeOn.Should().Be("201615");
    }

    [Fact]
    public void FromQsoLogged_OmitsEmptyFields()
    {
        var adif = WsjtxAdifBuilder.FromQsoLogged(Logged() with { Comments = "", Name = null, TxPower = "  " });

        adif.Should().NotContain("<comment").And.NotContain("<name").And.NotContain("<tx_pwr");
    }

    [Theory]
    [InlineData("<call:5>K1ABC <band:3>20m <eor>", "K1ABC")]
    [InlineData("\n<adif_ver:5>3.1.0\n<EOH>\n<CALL:6>dl1abc <eor>", "DL1ABC")]
    [InlineData("<call:5:S>K1ABC <eor>", "K1ABC")]
    [InlineData("<band:3>20m <eor>", null)]
    [InlineData("<call:50>K1ABC", null)]
    public void CallOf_ReadsTheCallField(string adif, string? expected)
    {
        WsjtxAdifBuilder.CallOf(adif).Should().Be(expected);
    }
}
