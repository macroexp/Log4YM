using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Log4YM.Contracts.Events;
using Log4YM.Contracts.Models;
using Log4YM.Server.Hubs;
using Log4YM.Server.Services.Udp.Wsjtx;
using Xunit;

namespace Log4YM.Server.Tests.Tests.Services.Udp.Wsjtx;

[Trait("Category", "Unit")]
public class WsjtxUdpProtocolTests
{
    private static readonly DateTime TimeOn = new(2026, 12, 12, 20, 15, 0, DateTimeKind.Utc);

    private readonly Mock<IWsjtxQsoHandler> _handler = new();
    private readonly Mock<ILogHubClient> _allClients = new();
    private readonly List<string> _handledAdif = new();
    private readonly List<WsjtxQsoInProgressEvent> _inProgress = new();
    private readonly WsjtxUdpProtocol _protocol;

    public WsjtxUdpProtocolTests()
    {
        _handler
            .Setup(h => h.HandleLoggedAdifAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<WsjtxLogMode>()))
            .Callback<string, string, string, WsjtxLogMode>((_, _, adif, _) => { lock (_handledAdif) _handledAdif.Add(adif); })
            .ReturnsAsync((string _, string _, string adif, WsjtxLogMode _) =>
                new WsjtxLogResult(WsjtxLogOutcome.Logged, WsjtxAdifBuilder.CallOf(adif), "id-1"));

        _allClients.Setup(c => c.OnWsjtxQsoInProgress(It.IsAny<WsjtxQsoInProgressEvent>()))
            .Callback<WsjtxQsoInProgressEvent>(e => _inProgress.Add(e))
            .Returns(Task.CompletedTask);
        var clients = new Mock<IHubClients<ILogHubClient>>();
        clients.Setup(c => c.All).Returns(_allClients.Object);
        var hub = new Mock<IHubContext<LogHub, ILogHubClient>>();
        hub.Setup(h => h.Clients).Returns(clients.Object);

        var services = new ServiceCollection();
        services.AddScoped(_ => _handler.Object);
        _protocol = new WsjtxUdpProtocol(services.BuildServiceProvider(), hub.Object, NullLogger<WsjtxUdpProtocol>.Instance)
        {
            AdifGracePeriod = TimeSpan.FromMilliseconds(100),
        };
    }

    private static FakeUdpIntegrationContext Context(WsjtxLogMode? mode = null, bool follow = true) => new(new UdpIntegrationConfig
    {
        Id = "int-1",
        Name = "Shack WSJT-X",
        Enabled = true,
        Wsjtx = mode == null && follow ? null : new WsjtxOptions { LogMode = mode ?? WsjtxLogMode.AutoLog, FollowQsoInProgress = follow },
    });

    private static byte[] QsoLogged(string call, string id = "JTDX") =>
        WsjtxPacketBuilder.Message(WsjtxMessageType.QsoLogged, id)
            .QDateTimeUtc(TimeOn.AddSeconds(75)).Utf8(call).Utf8("FN42").UInt64(14_075_123)
            .Utf8("FT8").Utf8("-10").Utf8("-12").Utf8("50").Utf8("").Utf8("").QDateTimeUtc(TimeOn)
            .Utf8("W8XYZ").Utf8("W8XYZ").Utf8("EN82")
            .Build();

    private static byte[] LoggedAdif(string call, string id = "JTDX") =>
        WsjtxPacketBuilder.LoggedAdif(WsjtxPacketBuilder.WsjtxAdif(call: call), id);

    private static byte[] Status(string? dxCall, bool txEnabled = true, bool transmitting = false,
        string report = "-10", string dxGrid = "FN42", ulong dial = 14_074_000, uint txDf = 1500, string id = "JTDX") =>
        WsjtxPacketBuilder.Message(WsjtxMessageType.Status, id)
            .UInt64(dial).Utf8("FT8").Utf8(dxCall).Utf8(report).Utf8("FT8")
            .Bool(txEnabled).Bool(transmitting).Bool(false)
            .UInt32(1200).UInt32(txDf).Utf8("W8XYZ").Utf8("EN82").Utf8(dxGrid)
            .Build();

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException();
            await Task.Delay(20);
        }
    }

    [Fact]
    public void Type_IsWsjtx()
    {
        _protocol.Type.Should().Be(UdpIntegrationType.Wsjtx);
    }

    #region Client tracking

    [Fact]
    public async Task Heartbeat_RecordsClientAndVersion()
    {
        var ctx = Context();

        await _protocol.ProcessAsync(ctx, WsjtxPacketBuilder.Heartbeat("JTDX", "2.2.159"));

        ctx.Status.ClientId.Should().Be("JTDX");
        ctx.Status.ClientVersion.Should().Be("2.2.159");
        ctx.Status.LastMessageUtc.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Close_ClearsClientAndPublishes()
    {
        var ctx = Context();
        await _protocol.ProcessAsync(ctx, WsjtxPacketBuilder.Heartbeat());

        await _protocol.ProcessAsync(ctx, WsjtxPacketBuilder.Close());

        ctx.Status.ClientId.Should().BeNull();
        ctx.Status.LastMessageUtc.Should().BeNull();
        ctx.Published.Should().ContainSingle();
    }

    [Fact]
    public async Task GarbageDatagram_IsIgnored()
    {
        var ctx = Context();

        await _protocol.ProcessAsync(ctx, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13 });

        ctx.Status.ClientId.Should().BeNull();
        ctx.Published.Should().BeEmpty();
    }

    #endregion

    #region Logged ADIF (type 12)

    [Theory]
    [InlineData(WsjtxLogMode.AutoLog)]
    [InlineData(WsjtxLogMode.Prefill)]
    public async Task LoggedAdif_UsesTheIntegrationsLogMode(WsjtxLogMode mode)
    {
        var adif = WsjtxPacketBuilder.WsjtxAdif();

        await _protocol.ProcessAsync(Context(mode), WsjtxPacketBuilder.LoggedAdif(adif, "WSJT-X"));

        _handler.Verify(h => h.HandleLoggedAdifAsync("Shack WSJT-X", "WSJT-X", adif, mode), Times.Once);
    }

    [Fact]
    public async Task LoggedAdif_WithoutOptions_DefaultsToAutoLog()
    {
        await _protocol.ProcessAsync(Context(), LoggedAdif("K1ABC"));

        _handler.Verify(h => h.HandleLoggedAdifAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), WsjtxLogMode.AutoLog), Times.Once);
    }

    [Fact]
    public async Task LoggedAdif_RecordsResultAndPublishes()
    {
        var ctx = Context();

        await _protocol.ProcessAsync(ctx, LoggedAdif("K1ABC"));

        ctx.Status.LastLoggedCallsign.Should().Be("K1ABC");
        ctx.Status.LastLogResult.Should().Be("Logged");
        ctx.Published.Should().ContainSingle().Which.LastLoggedCallsign.Should().Be("K1ABC");
    }

    [Fact]
    public async Task LoggedAdif_HandlerThrows_RecordsErrorWithoutCallsign()
    {
        _handler
            .Setup(h => h.HandleLoggedAdifAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<WsjtxLogMode>()))
            .ThrowsAsync(new InvalidOperationException("database down"));
        var ctx = Context();
        ctx.UpdateStatus(s => s with { LastLoggedCallsign = "OLD1" });

        var act = () => _protocol.ProcessAsync(ctx, LoggedAdif("K1ABC"));

        await act.Should().NotThrowAsync();
        ctx.Status.LastLogResult.Should().Be("Error");
        ctx.Status.LastLoggedCallsign.Should().BeNull();
    }

    #endregion

    #region QSO Logged (type 5) — fallback and de-duplication

    [Fact]
    public async Task QsoLoggedThenAdif_LogsOnceFromAdif()
    {
        // WSJT-X (and JTDX with ADIF sending on) send type 5 then type 12
        var ctx = Context();

        await _protocol.ProcessAsync(ctx, QsoLogged("K1ABC"));
        await _protocol.ProcessAsync(ctx, LoggedAdif("K1ABC"));
        await Task.Delay(300); // past the grace period

        _handledAdif.Should().ContainSingle().Which.Should().Be(WsjtxPacketBuilder.WsjtxAdif(call: "K1ABC"));
    }

    [Fact]
    public async Task AdifThenQsoLogged_LogsOnce()
    {
        var ctx = Context();

        await _protocol.ProcessAsync(ctx, LoggedAdif("K1ABC"));
        await _protocol.ProcessAsync(ctx, QsoLogged("K1ABC"));
        await Task.Delay(300);

        _handledAdif.Should().ContainSingle();
    }

    [Fact]
    public async Task QsoLoggedOnly_LogsFromItAfterGracePeriod()
    {
        // JTDX with "Enable sending logged QSO ADIF data" unticked only sends type 5
        var ctx = Context();

        await _protocol.ProcessAsync(ctx, QsoLogged("K1ABC"));
        _handledAdif.Should().BeEmpty("it waits for a type 12 first");

        await WaitUntilAsync(() => ctx.Status.LastLogResult == "Logged");
        _handledAdif.Should().ContainSingle()
            .Which.Should().Contain("<call:5>K1ABC").And.Contain("<station_callsign:5>W8XYZ");
        ctx.Status.LastLoggedCallsign.Should().Be("K1ABC");
        ctx.Published.Should().NotBeEmpty();
    }

    [Fact]
    public async Task QsoLoggedForTwoCalls_BothLogged()
    {
        var ctx = Context();

        await _protocol.ProcessAsync(ctx, QsoLogged("K1ABC"));
        await _protocol.ProcessAsync(ctx, QsoLogged("DL1ABC"));

        await WaitUntilAsync(() => { lock (_handledAdif) return _handledAdif.Count == 2; });
    }

    [Fact]
    public async Task AdifForOtherCall_DoesNotCancelPendingQsoLogged()
    {
        var ctx = Context();

        await _protocol.ProcessAsync(ctx, QsoLogged("K1ABC"));
        await _protocol.ProcessAsync(ctx, LoggedAdif("DL1ABC"));

        await WaitUntilAsync(() => { lock (_handledAdif) return _handledAdif.Count == 2; });
    }

    #endregion

    private static byte[] Decode(string message, bool isNew = true, string id = "JTDX") =>
        WsjtxPacketBuilder.Message(WsjtxMessageType.Decode, id)
            .Bool(isNew).UInt32(72_015_000).Int32(-12).Double(0.2).UInt32(1450)
            .Utf8("~").Utf8(message).Bool(false).Bool(false)
            .Build();

    #region Received report (Decode)

    [Theory]
    [InlineData("W8XYZ K1ABC -12", "K1ABC", "-12")]
    [InlineData("W8XYZ K1ABC R-05", "K1ABC", "-05")]
    [InlineData("W8XYZ K1ABC +3", "K1ABC", "+03")]
    [InlineData("w8xyz k1abc R+10", "K1ABC", "+10")]
    [InlineData("<W8XYZ> <K1ABC/P> -07", "K1ABC/P", "-07")]
    public void TryParseReportToMe_ReadsReports(string message, string from, string report)
    {
        WsjtxUdpProtocol.TryParseReportToMe(message, "W8XYZ", out var f, out var r).Should().BeTrue();
        f.Should().Be(from);
        r.Should().Be(report);
    }

    [Theory]
    [InlineData("W8XYZ K1ABC FN42")]   // grid, not a report
    [InlineData("W8XYZ K1ABC RR73")]
    [InlineData("W8XYZ K1ABC 73")]
    [InlineData("DL1ABC K1ABC -12")]   // to someone else
    [InlineData("CQ K1ABC FN42")]
    [InlineData("W8XYZ K1ABC")]
    [InlineData("W8XYZ <...> -12")]    // unresolved hash
    [InlineData("")]
    public void TryParseReportToMe_IgnoresOtherMessages(string message)
    {
        WsjtxUdpProtocol.TryParseReportToMe(message, "W8XYZ", out _, out _).Should().BeFalse();
    }

    [Fact]
    public void TryParseReportToMe_NeedsMyCall()
    {
        WsjtxUdpProtocol.TryParseReportToMe("W8XYZ K1ABC -12", null, out _, out _).Should().BeFalse();
    }

    [Fact]
    public async Task Decode_ReportFromCurrentDxCall_UpdatesQsoInProgress()
    {
        var ctx = Context();
        await _protocol.ProcessAsync(ctx, Status("K1ABC"));

        await _protocol.ProcessAsync(ctx, Decode("W8XYZ K1ABC R-12"));

        _inProgress.Should().HaveCount(2);
        _inProgress[0].ReportReceived.Should().BeNull();
        _inProgress[1].ReportReceived.Should().Be("-12");
        _inProgress[1].DxCall.Should().Be("K1ABC");
    }

    [Fact]
    public async Task Decode_ReportBeforeQsoStarts_IsIncludedWhenItStarts()
    {
        // They answered my CQ with a report; WSJT-X then picks their call and enables Tx
        var ctx = Context();
        await _protocol.ProcessAsync(ctx, Status("", txEnabled: false));

        await _protocol.ProcessAsync(ctx, Decode("W8XYZ K1ABC -08"));
        await _protocol.ProcessAsync(ctx, Status("K1ABC"));

        _inProgress.Should().ContainSingle().Which.ReportReceived.Should().Be("-08");
    }

    [Fact]
    public async Task Decode_ReportFromAnotherStation_DoesNotChangeCurrentQso()
    {
        var ctx = Context();
        await _protocol.ProcessAsync(ctx, Status("K1ABC"));

        await _protocol.ProcessAsync(ctx, Decode("W8XYZ DL1ABC -15"));

        _inProgress.Should().ContainSingle().Which.ReportReceived.Should().BeNull();
    }

    [Fact]
    public async Task Decode_SameReportAgain_SendsOnce()
    {
        var ctx = Context();
        await _protocol.ProcessAsync(ctx, Status("K1ABC"));

        await _protocol.ProcessAsync(ctx, Decode("W8XYZ K1ABC -12"));
        await _protocol.ProcessAsync(ctx, Decode("W8XYZ K1ABC R-12"));

        _inProgress.Should().HaveCount(2);
    }

    [Fact]
    public async Task Decode_Replayed_IsIgnored()
    {
        var ctx = Context();
        await _protocol.ProcessAsync(ctx, Status("K1ABC"));

        await _protocol.ProcessAsync(ctx, Decode("W8XYZ K1ABC -12", isNew: false));

        _inProgress.Should().ContainSingle();
    }

    [Fact]
    public async Task Decode_FollowDisabled_SendsNothing()
    {
        var ctx = Context(follow: false);
        await _protocol.ProcessAsync(ctx, Status("K1ABC"));

        await _protocol.ProcessAsync(ctx, Decode("W8XYZ K1ABC -12"));

        _inProgress.Should().BeEmpty();
    }

    [Fact]
    public async Task Decode_AfterLogging_DoesNotRefill()
    {
        var ctx = Context();
        await _protocol.ProcessAsync(ctx, Status("K1ABC"));
        await _protocol.ProcessAsync(ctx, LoggedAdif("K1ABC"));

        await _protocol.ProcessAsync(ctx, Decode("W8XYZ K1ABC RR73"));
        await _protocol.ProcessAsync(ctx, Decode("W8XYZ K1ABC R-12"));

        _inProgress.Should().ContainSingle();
    }

    [Fact]
    public async Task Decode_CountsAsHearingTheClient()
    {
        var ctx = Context();

        await _protocol.ProcessAsync(ctx, Decode("CQ K1ABC FN42"));

        ctx.Status.ClientId.Should().Be("JTDX");
    }

    #endregion

    #region QSO in progress (Status)

    [Fact]
    public async Task Status_WithDxCallAndTxEnabled_SendsQsoInProgress()
    {
        await _protocol.ProcessAsync(Context(), Status("k1abc", report: "-07"));

        var evt = _inProgress.Should().ContainSingle().Subject;
        evt.IntegrationName.Should().Be("Shack WSJT-X");
        evt.SourceId.Should().Be("JTDX");
        evt.DxCall.Should().Be("K1ABC");
        evt.DxGrid.Should().Be("FN42");
        evt.Band.Should().Be("20m");
        evt.Frequency.Should().BeApproximately(14075.5, 0.0001); // dial + Tx offset, in kHz
        evt.Mode.Should().Be("FT8");
        evt.ReportSent.Should().Be("-07");
    }

    [Fact]
    public async Task Status_RepeatedUnchanged_SendsOnce()
    {
        var ctx = Context();

        await _protocol.ProcessAsync(ctx, Status("K1ABC"));
        await _protocol.ProcessAsync(ctx, Status("K1ABC", transmitting: true));
        await _protocol.ProcessAsync(ctx, Status("K1ABC"));

        _inProgress.Should().ContainSingle();
    }

    [Fact]
    public async Task Status_ReportChanges_SendsUpdate()
    {
        var ctx = Context();

        await _protocol.ProcessAsync(ctx, Status("K1ABC", report: "-10"));
        await _protocol.ProcessAsync(ctx, Status("K1ABC", report: "-05"));

        _inProgress.Select(e => e.ReportSent).Should().Equal("-10", "-05");
    }

    [Fact]
    public async Task Status_TxNotEnabled_SendsNothing()
    {
        // Just clicking around decodes without starting a QSO
        await _protocol.ProcessAsync(Context(), Status("K1ABC", txEnabled: false));

        _inProgress.Should().BeEmpty();
    }

    [Fact]
    public async Task Status_NoDxCall_SendsNothing()
    {
        await _protocol.ProcessAsync(Context(), Status(""));
        await _protocol.ProcessAsync(Context(), Status(null));

        _inProgress.Should().BeEmpty();
    }

    [Fact]
    public async Task Status_FollowDisabled_SendsNothing()
    {
        await _protocol.ProcessAsync(Context(follow: false), Status("K1ABC"));

        _inProgress.Should().BeEmpty();
    }

    [Fact]
    public async Task Status_AfterQsoLogged_DoesNotRefillSameCall()
    {
        // WSJT-X keeps the DX call (and often Tx enabled) after logging
        var ctx = Context();
        await _protocol.ProcessAsync(ctx, Status("K1ABC"));
        await _protocol.ProcessAsync(ctx, LoggedAdif("K1ABC"));

        await _protocol.ProcessAsync(ctx, Status("K1ABC", report: "-03"));

        _inProgress.Should().ContainSingle();
    }

    [Fact]
    public async Task Status_NextCallAfterLogging_IsSent()
    {
        var ctx = Context();
        await _protocol.ProcessAsync(ctx, Status("K1ABC"));
        await _protocol.ProcessAsync(ctx, LoggedAdif("K1ABC"));

        await _protocol.ProcessAsync(ctx, Status("DL1ABC"));

        _inProgress.Select(e => e.DxCall).Should().Equal("K1ABC", "DL1ABC");
    }

    [Fact]
    public async Task Status_SameCallAgainAfterClearing_IsSentAgain()
    {
        var ctx = Context();
        await _protocol.ProcessAsync(ctx, Status("K1ABC"));
        await _protocol.ProcessAsync(ctx, Status(""));

        await _protocol.ProcessAsync(ctx, Status("K1ABC"));

        _inProgress.Should().HaveCount(2);
    }

    [Fact]
    public async Task Status_TwoInstances_TrackedSeparately()
    {
        var ctx = Context();

        await _protocol.ProcessAsync(ctx, Status("K1ABC", id: "WSJT-X - rig1"));
        await _protocol.ProcessAsync(ctx, Status("K1ABC", id: "WSJT-X - rig2"));

        _inProgress.Select(e => e.SourceId).Should().Equal("WSJT-X - rig1", "WSJT-X - rig2");
    }

    #endregion
}
