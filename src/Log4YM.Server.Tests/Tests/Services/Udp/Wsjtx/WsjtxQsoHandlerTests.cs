using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Log4YM.Contracts.Api;
using Log4YM.Contracts.Events;
using Log4YM.Contracts.Models;
using Log4YM.Server.Core.Database;
using Log4YM.Server.Hubs;
using Log4YM.Server.Services;
using Log4YM.Server.Services.Udp.Wsjtx;
using Xunit;

namespace Log4YM.Server.Tests.Tests.Services.Udp.Wsjtx;

[Trait("Category", "Unit")]
public class WsjtxQsoHandlerTests
{
    private readonly Mock<IQsoService> _qsoService = new();
    private readonly Mock<IQrzService> _qrz = new();
    private readonly Mock<ILogHubClient> _allClients = new();
    private readonly WsjtxQsoHandler _handler;
    private Qso? _savedQso;

    public WsjtxQsoHandlerTests()
    {
        // Real ADIF parser so the test exercises what WSJT-X actually sends
        var adifService = new AdifService(
            new Mock<IQsoRepository>().Object,
            new Mock<ISettingsRepository>().Object,
            new Mock<IHubContext<LogHub, ILogHubClient>>().Object,
            NullLogger<AdifService>.Instance);

        var hub = new Mock<IHubContext<LogHub, ILogHubClient>>();
        var clients = new Mock<IHubClients<ILogHubClient>>();
        clients.Setup(c => c.All).Returns(_allClients.Object);
        hub.Setup(h => h.Clients).Returns(clients.Object);

        _qsoService
            .Setup(s => s.FindDuplicateAsync(It.IsAny<Qso>(), It.IsAny<TimeSpan>()))
            .ReturnsAsync((QsoResponse?)null);
        _qsoService
            .Setup(s => s.CreateFromQsoAsync(It.IsAny<Qso>()))
            .Callback<Qso>(q => _savedQso = q)
            .ReturnsAsync((Qso q) => Response("new-id", q.Callsign));

        _qrz.Setup(q => q.LookupCallsignAsync(It.IsAny<string>())).ReturnsAsync((QrzCallsignInfo?)null);

        _handler = new WsjtxQsoHandler(adifService, _qsoService.Object, _qrz.Object, hub.Object,
            NullLogger<WsjtxQsoHandler>.Instance)
        {
            QrzTimeout = TimeSpan.FromMilliseconds(300),
        };
    }

    private static QsoResponse Response(string id, string call) =>
        new(id, call, DateTime.UtcNow, "2015", null, "20m", "FT8", 14075.0, "-10", "-12", null, null, DateTime.UtcNow);

    #region AutoLog

    [Fact]
    public async Task AutoLog_NewQso_SavesParsedQso()
    {
        var result = await _handler.HandleLoggedAdifAsync("Shack WSJT-X", "WSJT-X", WsjtxPacketBuilder.WsjtxAdif(), WsjtxLogMode.AutoLog);

        result.Outcome.Should().Be(WsjtxLogOutcome.Logged);
        result.Callsign.Should().Be("K1ABC");
        result.QsoId.Should().Be("new-id");

        _savedQso.Should().NotBeNull();
        _savedQso!.Callsign.Should().Be("K1ABC");
        _savedQso.Band.Should().Be("20m");
        _savedQso.Mode.Should().Be("FT8");
        _savedQso.Frequency.Should().BeApproximately(14075.123, 0.0001); // stored in kHz
        _savedQso.RstSent.Should().Be("-10");
        _savedQso.RstRcvd.Should().Be("-12");
        _savedQso.Grid.Should().Be("FN42");
        _savedQso.TimeOn.Should().Be("201500");
        _savedQso.QsoDate.Should().Be(new DateTime(2026, 12, 12, 20, 15, 0, DateTimeKind.Utc));
    }

    [Fact]
    public async Task AutoLog_KeepsMyStationFieldsForAdifExport()
    {
        await _handler.HandleLoggedAdifAsync("Shack WSJT-X", "WSJT-X", WsjtxPacketBuilder.WsjtxAdif(), WsjtxLogMode.AutoLog);

        _savedQso!.AdifExtra.Should().NotBeNull();
        _savedQso.AdifExtra!["station_callsign"].AsString.Should().Be("W8XYZ");
        _savedQso.AdifExtra["my_gridsquare"].AsString.Should().Be("EN82");
    }

    [Fact]
    public async Task AutoLog_ChecksForDuplicatesWithinWindow()
    {
        await _handler.HandleLoggedAdifAsync("Shack WSJT-X", "WSJT-X", WsjtxPacketBuilder.WsjtxAdif(), WsjtxLogMode.AutoLog);

        _qsoService.Verify(s => s.FindDuplicateAsync(
            It.Is<Qso>(q => q.Callsign == "K1ABC"),
            WsjtxQsoHandler.DuplicateWindow), Times.Once);
    }

    [Fact]
    public async Task AutoLog_Duplicate_DoesNotSave()
    {
        _qsoService
            .Setup(s => s.FindDuplicateAsync(It.IsAny<Qso>(), It.IsAny<TimeSpan>()))
            .ReturnsAsync(Response("existing-id", "K1ABC"));

        var result = await _handler.HandleLoggedAdifAsync("Shack WSJT-X", "WSJT-X", WsjtxPacketBuilder.WsjtxAdif(), WsjtxLogMode.AutoLog);

        result.Outcome.Should().Be(WsjtxLogOutcome.Duplicate);
        result.QsoId.Should().Be("existing-id");
        _qsoService.Verify(s => s.CreateFromQsoAsync(It.IsAny<Qso>()), Times.Never);
    }

    [Fact]
    public async Task AutoLog_DoesNotSendPrefill()
    {
        await _handler.HandleLoggedAdifAsync("Shack WSJT-X", "WSJT-X", WsjtxPacketBuilder.WsjtxAdif(), WsjtxLogMode.AutoLog);

        _allClients.Verify(c => c.OnWsjtxQsoPrefill(It.IsAny<WsjtxQsoPrefillEvent>()), Times.Never);
    }

    #endregion

    #region QRZ details on auto-logged QSOs

    private static QrzCallsignInfo Qrz(string? first = "Robert", string? last = "Smith", string? grid = "FN42li",
        double? lat = 42.36, double? lon = -71.06) => new(
        Callsign: "K1ABC", Name: last, FirstName: first, Address: null, City: "Boston", State: "MA",
        Country: "United States", Grid: grid, Latitude: lat, Longitude: lon, Dxcc: 291, CqZone: 5, ItuZone: 8,
        Email: null, QslManager: null, ImageUrl: null, LicenseExpiration: null);

    [Fact]
    public async Task AutoLog_FillsNameAndDetailsFromQrz()
    {
        _qrz.Setup(q => q.LookupCallsignAsync("K1ABC")).ReturnsAsync(Qrz());

        await _handler.HandleLoggedAdifAsync("Shack", "WSJT-X", WsjtxPacketBuilder.WsjtxAdif(), WsjtxLogMode.AutoLog);

        _savedQso!.Name.Should().Be("Robert Smith");
        _savedQso.Station!.Name.Should().Be("Robert Smith");
        _savedQso.Station.Qth.Should().Be("Boston");
        _savedQso.Station.State.Should().Be("MA");
        _savedQso.Station.CqZone.Should().Be(5);
        _savedQso.Station.ItuZone.Should().Be(8);
        // QRZ coordinates fall inside the grid worked (FN42), so the precise ones are kept
        _savedQso.Station.Latitude.Should().Be(42.36);
        _savedQso.Station.Longitude.Should().Be(-71.06);
    }

    [Fact]
    public async Task AutoLog_KeepsWhatWsjtxSent()
    {
        _qrz.Setup(q => q.LookupCallsignAsync("K1ABC")).ReturnsAsync(Qrz(grid: "FN31pr"));
        var adif = WsjtxPacketBuilder.WsjtxAdif().Replace("<EOR>", "<name:3>Bob <EOR>");

        await _handler.HandleLoggedAdifAsync("Shack", "WSJT-X", adif, WsjtxLogMode.AutoLog);

        _savedQso!.Name.Should().Be("Bob");
        _savedQso.Grid.Should().Be("FN42"); // WSJT-X's grid, not QRZ's FN31pr
        _savedQso.Station!.Grid.Should().Be("FN42");
    }

    [Fact]
    public async Task AutoLog_QrzAddressOutsideGridWorked_UsesGridForLocation()
    {
        // Portable: QRZ has a home address in Boston, WSJT-X logged FN54
        _qrz.Setup(q => q.LookupCallsignAsync("K1ABC")).ReturnsAsync(Qrz());

        await _handler.HandleLoggedAdifAsync("Shack", "WSJT-X", WsjtxPacketBuilder.WsjtxAdif(grid: "FN54"), WsjtxLogMode.AutoLog);

        _savedQso!.Station!.Latitude.Should().BeApproximately(44.5, 1e-9);
        _savedQso.Station.Longitude.Should().BeApproximately(-69.0, 1e-9);
    }

    [Fact]
    public async Task AutoLog_NoGridFromWsjtx_UsesQrzGrid()
    {
        _qrz.Setup(q => q.LookupCallsignAsync("K1ABC")).ReturnsAsync(Qrz());
        var adif = WsjtxPacketBuilder.WsjtxAdif().Replace("<gridsquare:4>FN42 ", "");

        await _handler.HandleLoggedAdifAsync("Shack", "WSJT-X", adif, WsjtxLogMode.AutoLog);

        _savedQso!.Grid.Should().Be("FN42li");
    }

    [Fact]
    public async Task AutoLog_NoQrzRecord_SavesAnyway()
    {
        var result = await _handler.HandleLoggedAdifAsync("Shack", "WSJT-X", WsjtxPacketBuilder.WsjtxAdif(), WsjtxLogMode.AutoLog);

        result.Outcome.Should().Be(WsjtxLogOutcome.Logged);
        _savedQso!.Name.Should().BeNull();
    }

    [Fact]
    public async Task AutoLog_QrzFails_SavesAnyway()
    {
        _qrz.Setup(q => q.LookupCallsignAsync(It.IsAny<string>())).ThrowsAsync(new HttpRequestException("offline"));

        var result = await _handler.HandleLoggedAdifAsync("Shack", "WSJT-X", WsjtxPacketBuilder.WsjtxAdif(), WsjtxLogMode.AutoLog);

        result.Outcome.Should().Be(WsjtxLogOutcome.Logged);
    }

    [Fact]
    public async Task AutoLog_QrzTooSlow_SavesWithoutWaiting()
    {
        _qrz.Setup(q => q.LookupCallsignAsync(It.IsAny<string>()))
            .Returns(async () => { await Task.Delay(5000); return Qrz(); });
        var started = DateTime.UtcNow;

        var result = await _handler.HandleLoggedAdifAsync("Shack", "WSJT-X", WsjtxPacketBuilder.WsjtxAdif(), WsjtxLogMode.AutoLog);

        result.Outcome.Should().Be(WsjtxLogOutcome.Logged);
        (DateTime.UtcNow - started).Should().BeLessThan(TimeSpan.FromSeconds(3));
        _savedQso!.Name.Should().BeNull();
    }

    [Fact]
    public async Task AutoLog_Duplicate_DoesNotLookUpQrz()
    {
        _qsoService
            .Setup(s => s.FindDuplicateAsync(It.IsAny<Qso>(), It.IsAny<TimeSpan>()))
            .ReturnsAsync(Response("existing-id", "K1ABC"));

        await _handler.HandleLoggedAdifAsync("Shack", "WSJT-X", WsjtxPacketBuilder.WsjtxAdif(), WsjtxLogMode.AutoLog);

        _qrz.Verify(q => q.LookupCallsignAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Prefill_DoesNotLookUpQrz()
    {
        // The Log Entry panel adds the QRZ details itself when the operator saves
        await _handler.HandleLoggedAdifAsync("Shack", "WSJT-X", WsjtxPacketBuilder.WsjtxAdif(), WsjtxLogMode.Prefill);

        _qrz.Verify(q => q.LookupCallsignAsync(It.IsAny<string>()), Times.Never);
    }

    [Theory]
    [InlineData("Robert", "Smith", "Robert Smith")]
    [InlineData(null, "Smith", "Smith")]
    [InlineData("Robert", null, "Robert")]
    [InlineData(" ", " ", null)]
    public void ApplyQrz_BuildsFullName(string? first, string? last, string? expected)
    {
        var qso = new Qso { Callsign = "K1ABC" };

        WsjtxQsoHandler.ApplyQrz(qso, Qrz(first, last));

        qso.Name.Should().Be(expected);
    }

    #endregion

    #region Prefill

    [Fact]
    public async Task Prefill_SendsEventAndDoesNotSave()
    {
        WsjtxQsoPrefillEvent? sent = null;
        _allClients.Setup(c => c.OnWsjtxQsoPrefill(It.IsAny<WsjtxQsoPrefillEvent>()))
            .Callback<WsjtxQsoPrefillEvent>(e => sent = e)
            .Returns(Task.CompletedTask);

        var result = await _handler.HandleLoggedAdifAsync("Shack WSJT-X", "JTDX", WsjtxPacketBuilder.WsjtxAdif(), WsjtxLogMode.Prefill);

        result.Outcome.Should().Be(WsjtxLogOutcome.Prefilled);
        _qsoService.Verify(s => s.CreateFromQsoAsync(It.IsAny<Qso>()), Times.Never);
        _qsoService.Verify(s => s.FindDuplicateAsync(It.IsAny<Qso>(), It.IsAny<TimeSpan>()), Times.Never);

        sent.Should().NotBeNull();
        sent!.IntegrationName.Should().Be("Shack WSJT-X");
        sent.SourceId.Should().Be("JTDX");
        sent.Callsign.Should().Be("K1ABC");
        sent.Band.Should().Be("20m");
        sent.Mode.Should().Be("FT8");
        sent.Frequency.Should().BeApproximately(14075.123, 0.0001);
        sent.RstSent.Should().Be("-10");
        sent.RstRcvd.Should().Be("-12");
        sent.Grid.Should().Be("FN42");
        sent.TimeOn.Should().Be("201500");
        sent.QsoDate.Should().Be(new DateTime(2026, 12, 12, 20, 15, 0, DateTimeKind.Utc));
    }

    [Fact]
    public async Task Prefill_Ft4LoggedAsMfsk_ShowsFt4()
    {
        WsjtxQsoPrefillEvent? sent = null;
        _allClients.Setup(c => c.OnWsjtxQsoPrefill(It.IsAny<WsjtxQsoPrefillEvent>()))
            .Callback<WsjtxQsoPrefillEvent>(e => sent = e)
            .Returns(Task.CompletedTask);

        await _handler.HandleLoggedAdifAsync("Shack WSJT-X", "WSJT-X",
            WsjtxPacketBuilder.WsjtxAdif(mode: "MFSK", submode: "FT4"), WsjtxLogMode.Prefill);

        sent!.Mode.Should().Be("FT4");
    }

    #endregion

    #region Invalid input

    [Theory]
    [InlineData("")]
    [InlineData("<programid:6>WSJT-X <EOH>")]
    [InlineData("<call:5>K1ABC <band:3>20m <EOR>")] // no QSO_DATE
    public async Task InvalidAdif_ReturnsInvalidAndDoesNothing(string adif)
    {
        var result = await _handler.HandleLoggedAdifAsync("Shack WSJT-X", "WSJT-X", adif, WsjtxLogMode.AutoLog);

        result.Outcome.Should().Be(WsjtxLogOutcome.Invalid);
        _qsoService.Verify(s => s.CreateFromQsoAsync(It.IsAny<Qso>()), Times.Never);
        _allClients.Verify(c => c.OnWsjtxQsoPrefill(It.IsAny<WsjtxQsoPrefillEvent>()), Times.Never);
    }

    #endregion
}
