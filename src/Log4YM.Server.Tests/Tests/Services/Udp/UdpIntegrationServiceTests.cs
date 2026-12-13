using System.Net;
using System.Net.Sockets;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Log4YM.Contracts.Events;
using Log4YM.Contracts.Models;
using Log4YM.Server.Core.Database;
using Log4YM.Server.Core.Database.LiteDb;
using Log4YM.Server.Hubs;
using Log4YM.Server.Services;
using Log4YM.Server.Services.Udp;
using Log4YM.Server.Services.Udp.Wsjtx;
using Log4YM.Server.Tests.Fixtures;
using Log4YM.Server.Tests.Tests.Services.Udp.Wsjtx;
using Xunit;

namespace Log4YM.Server.Tests.Tests.Services.Udp;

/// <summary>
/// Runs the integration service on real UDP sockets with the real WSJT-X protocol, and checks
/// that QSOs sent the way WSJT-X sends them end up in a real (LiteDB) log.
/// </summary>
[Trait("Category", "Integration")]
public class UdpIntegrationServiceTests : IDisposable
{
    private readonly LiteDbTestFixture _fixture = new();
    private readonly LiteQsoRepository _qsoRepo;
    private readonly Mock<ILogHubClient> _allClients = new();
    private readonly Mock<IQrzService> _qrz = new();
    private readonly ICallsignLookupService _lookup;
    private readonly UdpIntegrationService _service;
    private readonly UserSettings _settings = new();

    public UdpIntegrationServiceTests()
    {
        _qsoRepo = new LiteQsoRepository(_fixture.Context);
        var settingsRepo = new Mock<ISettingsRepository>();
        settingsRepo.Setup(r => r.GetAsync(It.IsAny<string>())).ReturnsAsync(() => _settings);

        var clients = new Mock<IHubClients<ILogHubClient>>();
        clients.Setup(c => c.All).Returns(_allClients.Object);
        var hub = new Mock<IHubContext<LogHub, ILogHubClient>>();
        hub.Setup(h => h.Clients).Returns(clients.Object);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(hub.Object);
        services.AddSingleton<IQsoRepository>(_qsoRepo);
        services.AddSingleton(settingsRepo.Object);
        services.AddScoped<IAdifService, AdifService>();
        services.AddSingleton<ICallsignLookupService>(sp => new CallsignLookupService(
            sp.GetRequiredService<IServiceScopeFactory>(), NullLogger<CallsignLookupService>.Instance));
        services.AddScoped<IQsoCompletionService, QsoCompletionService>();
        services.AddScoped<IQsoService>(sp => new QsoService(sp.GetRequiredService<IQsoRepository>(), hub.Object,
            completion: sp.GetRequiredService<IQsoCompletionService>()));
        services.AddSingleton(_qrz.Object);
        services.AddScoped<IWsjtxQsoHandler, WsjtxQsoHandler>();
        services.AddSingleton<IUdpProtocol>(sp => new WsjtxUdpProtocol(sp, hub.Object, NullLogger<WsjtxUdpProtocol>.Instance)
        {
            AdifGracePeriod = TimeSpan.FromMilliseconds(200),
        });
        var provider = services.BuildServiceProvider();
        _lookup = provider.GetRequiredService<ICallsignLookupService>();

        _service = new UdpIntegrationService(NullLogger<UdpIntegrationService>.Instance, hub.Object, provider,
            provider.GetServices<IUdpProtocol>());
    }

    public void Dispose()
    {
        _service.Dispose();
        _fixture.Dispose();
    }

    #region Helpers

    private static int FreeUdpPort()
    {
        using var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
    }

    private UdpIntegrationConfig AddWsjtx(string name, int? port = null, WsjtxLogMode mode = WsjtxLogMode.AutoLog)
    {
        var config = new UdpIntegrationConfig
        {
            Name = name,
            Enabled = true,
            ListenPort = port ?? FreeUdpPort(),
            Wsjtx = new WsjtxOptions { LogMode = mode },
        };
        _settings.UdpIntegrations.Add(config);
        return config;
    }

    private UdpIntegrationStatusEvent StatusOf(UdpIntegrationConfig config) =>
        _service.GetStatuses().Single(s => s.IntegrationId == config.Id);

    private static async Task WaitUntilAsync(Func<bool> condition, string what, int timeoutMs = 10_000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException($"Timed out waiting for {what}");
            await Task.Delay(50);
        }
    }

    private static async Task SendAsync(int port, byte[] packet)
    {
        using var sender = new UdpClient(AddressFamily.InterNetwork);
        await sender.SendAsync(packet, packet.Length, new IPEndPoint(IPAddress.Loopback, port));
    }

    private static byte[] LoggedQso(string call, string id = "WSJT-X") =>
        WsjtxPacketBuilder.LoggedAdif(WsjtxPacketBuilder.WsjtxAdif(call: call), id);

    #endregion

    #region Logging

    [Fact]
    public async Task AutoLog_QsoFromWsjtx_IsSavedToLog()
    {
        var wsjtx = AddWsjtx("WSJT-X");
        await _service.ReconcileAsync();

        await SendAsync(wsjtx.ListenPort, WsjtxPacketBuilder.Heartbeat());
        await SendAsync(wsjtx.ListenPort, WsjtxPacketBuilder.LoggedAdif(WsjtxPacketBuilder.WsjtxAdif(call: "JA1XYZ", grid: "PM95")));

        await WaitUntilAsync(() => _qsoRepo.GetCountAsync().Result == 1, "QSO to be saved");
        var qso = (await _qsoRepo.GetAllAsync()).Single();
        qso.Callsign.Should().Be("JA1XYZ");
        qso.Grid.Should().Be("PM95");
        qso.Frequency.Should().BeApproximately(14075.123, 0.0001);
        qso.QsoDate.ToUniversalTime().Should().Be(new DateTime(2026, 12, 12, 20, 15, 0, DateTimeKind.Utc));
        StatusOf(wsjtx).ClientId.Should().Be("WSJT-X");
    }

    [Fact]
    public async Task AutoLog_SavedQsoGetsQrzName()
    {
        _qrz.Setup(q => q.LookupCallsignAsync("JA1XYZ")).ReturnsAsync(new QrzCallsignInfo(
            "JA1XYZ", "Tanaka", "Hiro", null, "Tokyo", null, "Japan", "PM95", 35.68, 139.76, 339, 25, 45,
            null, null, null, null));
        var wsjtx = AddWsjtx("WSJT-X");
        await _service.ReconcileAsync();

        await SendAsync(wsjtx.ListenPort, WsjtxPacketBuilder.LoggedAdif(WsjtxPacketBuilder.WsjtxAdif(call: "JA1XYZ", grid: "PM95")));

        await WaitUntilAsync(() => _qsoRepo.GetCountAsync().Result == 1, "QSO to be saved");
        var qso = (await _qsoRepo.GetAllAsync()).Single();
        qso.Name.Should().Be("Hiro Tanaka");
        qso.Station!.Qth.Should().Be("Tokyo");
        qso.Station.CqZone.Should().Be(25);
    }

    [Fact]
    public async Task FollowedThenAutoLogged_AsksQrzOnce()
    {
        _qrz.Setup(q => q.LookupCallsignAsync("JA1XYZ")).ReturnsAsync(new QrzCallsignInfo(
            "JA1XYZ", "Tanaka", "Hiro", null, "Tokyo", null, "Japan", "PM95", 35.68, 139.76, 339, 25, 45,
            null, null, null, null));
        var wsjtx = AddWsjtx("WSJT-X");
        await _service.ReconcileAsync();

        // The Log Entry panel looks the call up while following the QSO (twice: call, then grid)...
        await _lookup.LookupAsync("JA1XYZ");
        await _lookup.LookupAsync("JA1XYZ");
        // ...then WSJT-X logs it and the server completes it
        await SendAsync(wsjtx.ListenPort, WsjtxPacketBuilder.LoggedAdif(WsjtxPacketBuilder.WsjtxAdif(call: "JA1XYZ", grid: "PM95")));

        await WaitUntilAsync(() => _qsoRepo.GetCountAsync().Result == 1, "QSO to be saved");
        (await _qsoRepo.GetAllAsync()).Single().Name.Should().Be("Hiro Tanaka");
        _qrz.Verify(q => q.LookupCallsignAsync("JA1XYZ"), Times.Once);
    }

    [Fact]
    public async Task AutoLog_SameQsoTwice_IsSavedOnce()
    {
        var wsjtx = AddWsjtx("WSJT-X");
        await _service.ReconcileAsync();

        await SendAsync(wsjtx.ListenPort, LoggedQso("K1ABC"));
        await WaitUntilAsync(() => StatusOf(wsjtx).LastLogResult == "Logged", "first QSO");
        await SendAsync(wsjtx.ListenPort, LoggedQso("K1ABC"));
        await WaitUntilAsync(() => StatusOf(wsjtx).LastLogResult == "Duplicate", "duplicate to be detected");

        (await _qsoRepo.GetCountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Prefill_QsoFromWsjtx_IsSentToClientsNotSaved()
    {
        var wsjtx = AddWsjtx("Shack WSJT-X", mode: WsjtxLogMode.Prefill);
        await _service.ReconcileAsync();

        await SendAsync(wsjtx.ListenPort, LoggedQso("VK2ABC"));

        await WaitUntilAsync(() => StatusOf(wsjtx).LastLogResult == "Prefilled", "prefill");
        _allClients.Verify(c => c.OnWsjtxQsoPrefill(It.Is<WsjtxQsoPrefillEvent>(e =>
            e.Callsign == "VK2ABC" && e.IntegrationName == "Shack WSJT-X")), Times.Once);
        (await _qsoRepo.GetCountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task JtdxWithoutAdifSending_QsoLoggedIsStillSaved()
    {
        var jtdx = AddWsjtx("JTDX");
        await _service.ReconcileAsync();

        await SendAsync(jtdx.ListenPort, WsjtxPacketBuilder.Message(WsjtxMessageType.QsoLogged, "JTDX")
            .QDateTimeUtc(new DateTime(2026, 12, 12, 20, 16, 15, DateTimeKind.Utc)).Utf8("JA1XYZ").Utf8("PM95").UInt64(14_075_123)
            .Utf8("FT8").Utf8("-10").Utf8("-12").Utf8("50").Utf8("").Utf8("")
            .QDateTimeUtc(new DateTime(2026, 12, 12, 20, 15, 0, DateTimeKind.Utc))
            .Utf8("W8XYZ").Utf8("W8XYZ").Utf8("EN82")
            .Build());

        await WaitUntilAsync(() => _qsoRepo.GetCountAsync().Result == 1, "QSO to be saved");
        var qso = (await _qsoRepo.GetAllAsync()).Single();
        qso.Callsign.Should().Be("JA1XYZ");
        qso.Grid.Should().Be("PM95");
        qso.Band.Should().Be("20m");
        qso.QsoDate.ToUniversalTime().Should().Be(new DateTime(2026, 12, 12, 20, 15, 0, DateTimeKind.Utc));
    }

    [Fact]
    public async Task WsjtxSendingBothMessages_IsSavedOnce()
    {
        var wsjtx = AddWsjtx("WSJT-X");
        await _service.ReconcileAsync();

        await SendAsync(wsjtx.ListenPort, WsjtxPacketBuilder.Message(WsjtxMessageType.QsoLogged)
            .QDateTimeUtc(new DateTime(2026, 12, 12, 20, 16, 15, DateTimeKind.Utc)).Utf8("K1ABC").Utf8("FN42").UInt64(14_075_123)
            .Utf8("FT8").Utf8("-10").Utf8("-12").Utf8("50").Utf8("").Utf8("")
            .QDateTimeUtc(new DateTime(2026, 12, 12, 20, 15, 0, DateTimeKind.Utc))
            .Build());
        await SendAsync(wsjtx.ListenPort, LoggedQso("K1ABC"));

        await WaitUntilAsync(() => StatusOf(wsjtx).LastLogResult == "Logged", "QSO");
        await Task.Delay(600); // past the grace period
        (await _qsoRepo.GetCountAsync()).Should().Be(1);
        StatusOf(wsjtx).LastLogResult.Should().Be("Logged");
    }

    [Fact]
    public async Task StatusWithDxCall_SendsQsoInProgress()
    {
        var wsjtx = AddWsjtx("WSJT-X");
        await _service.ReconcileAsync();

        await SendAsync(wsjtx.ListenPort, WsjtxPacketBuilder.Message(WsjtxMessageType.Status)
            .UInt64(14_074_000).Utf8("FT8").Utf8("K1ABC").Utf8("-10").Utf8("FT8")
            .Bool(true).Bool(false).Bool(false).UInt32(1200).UInt32(1500).Utf8("W8XYZ").Utf8("EN82").Utf8("FN42")
            .Build());

        await WaitUntilAsync(() => _allClients.Invocations.Any(i => i.Method.Name == nameof(ILogHubClient.OnWsjtxQsoInProgress)),
            "QSO in progress");
        _allClients.Verify(c => c.OnWsjtxQsoInProgress(It.Is<WsjtxQsoInProgressEvent>(e =>
            e.DxCall == "K1ABC" && e.IntegrationName == "WSJT-X")), Times.Once);
    }

    [Fact]
    public async Task LogModeChange_TakesEffectWithoutRestart()
    {
        var wsjtx = AddWsjtx("WSJT-X", mode: WsjtxLogMode.Prefill);
        await _service.ReconcileAsync();

        wsjtx.Wsjtx!.LogMode = WsjtxLogMode.AutoLog;
        await _service.ReconcileAsync();
        await SendAsync(wsjtx.ListenPort, LoggedQso("K1ABC"));

        await WaitUntilAsync(() => _qsoRepo.GetCountAsync().Result == 1, "QSO to be saved");
    }

    #endregion

    #region Several integrations

    [Fact]
    public async Task TwoInstances_OnDifferentPorts_BothLog()
    {
        var rig1 = AddWsjtx("WSJT-X Rig 1");
        var rig2 = AddWsjtx("WSJT-X Rig 2");
        await _service.ReconcileAsync();

        await SendAsync(rig1.ListenPort, LoggedQso("K1ABC", id: "WSJT-X - IC7300"));
        await SendAsync(rig2.ListenPort, LoggedQso("DL1ABC", id: "WSJT-X - FT991"));

        await WaitUntilAsync(() => _qsoRepo.GetCountAsync().Result == 2, "both QSOs to be saved");
        (await _qsoRepo.GetAllAsync()).Select(q => q.Callsign).Should().BeEquivalentTo("K1ABC", "DL1ABC");
        StatusOf(rig1).ClientId.Should().Be("WSJT-X - IC7300");
        StatusOf(rig2).ClientId.Should().Be("WSJT-X - FT991");
    }

    [Fact]
    public async Task TwoInstances_OnSamePort_SecondReportsConflict()
    {
        var port = FreeUdpPort();
        var first = AddWsjtx("First", port);
        var second = AddWsjtx("Second", port);

        await _service.ReconcileAsync();

        StatusOf(first).Listening.Should().BeTrue();
        StatusOf(second).Listening.Should().BeFalse();
        StatusOf(second).ErrorMessage.Should().Contain("already used by 'First'");
    }

    [Fact]
    public async Task ConflictResolved_SecondStartsListening()
    {
        var port = FreeUdpPort();
        AddWsjtx("First", port);
        var second = AddWsjtx("Second", port);
        await _service.ReconcileAsync();

        second.ListenPort = FreeUdpPort();
        await _service.ReconcileAsync();

        StatusOf(second).Listening.Should().BeTrue();
        StatusOf(second).ErrorMessage.Should().BeNull();
    }

    [Fact]
    public async Task GetStatuses_FollowsSettingsOrder_IncludingDisabled()
    {
        var a = AddWsjtx("A");
        var b = AddWsjtx("B");
        b.Enabled = false;
        var c = AddWsjtx("C");

        await _service.ReconcileAsync();

        _service.GetStatuses().Select(s => s.Name).Should().Equal("A", "B", "C");
        StatusOf(b).Enabled.Should().BeFalse();
        StatusOf(b).Listening.Should().BeFalse();
        StatusOf(a).Listening.Should().BeTrue();
        StatusOf(c).Listening.Should().BeTrue();
    }

    #endregion

    #region Lifecycle

    [Fact]
    public async Task Removed_StopsListenerAndFreesPort()
    {
        var wsjtx = AddWsjtx("WSJT-X");
        await _service.ReconcileAsync();

        _settings.UdpIntegrations.Clear();
        await _service.ReconcileAsync();

        _service.GetStatuses().Should().BeEmpty();
        var rebind = () => new UdpClient(new IPEndPoint(IPAddress.Any, wsjtx.ListenPort)).Dispose();
        rebind.Should().NotThrow();
    }

    [Fact]
    public async Task Disabled_StopsListener()
    {
        var wsjtx = AddWsjtx("WSJT-X");
        await _service.ReconcileAsync();

        wsjtx.Enabled = false;
        await _service.ReconcileAsync();

        StatusOf(wsjtx).Listening.Should().BeFalse();
        StatusOf(wsjtx).Enabled.Should().BeFalse();
    }

    [Fact]
    public async Task PortChange_RestartsOnNewPort()
    {
        var wsjtx = AddWsjtx("WSJT-X");
        await _service.ReconcileAsync();

        wsjtx.ListenPort = FreeUdpPort();
        await _service.ReconcileAsync();
        await SendAsync(wsjtx.ListenPort, LoggedQso("K1ABC"));

        StatusOf(wsjtx).Port.Should().Be(wsjtx.ListenPort);
        await WaitUntilAsync(() => _qsoRepo.GetCountAsync().Result == 1, "QSO on the new port");
    }

    [Fact]
    public async Task PortBusy_ReportsError_ThenRecoversWhenFreed()
    {
        var port = FreeUdpPort();
        var squatter = new UdpClient(new IPEndPoint(IPAddress.Any, port));
        var wsjtx = AddWsjtx("WSJT-X", port);

        await _service.ReconcileAsync();
        StatusOf(wsjtx).Listening.Should().BeFalse();
        StatusOf(wsjtx).ErrorMessage.Should().Contain("already in use by another program");

        squatter.Dispose();
        await _service.ReconcileAsync();
        StatusOf(wsjtx).Listening.Should().BeTrue();
        StatusOf(wsjtx).ErrorMessage.Should().BeNull();
    }

    [Fact]
    public async Task InvalidMulticastAddress_ReportsError()
    {
        var wsjtx = AddWsjtx("WSJT-X");
        wsjtx.MulticastEnabled = true;
        wsjtx.MulticastAddress = "192.168.1.1";

        await _service.ReconcileAsync();

        StatusOf(wsjtx).Listening.Should().BeFalse();
        StatusOf(wsjtx).ErrorMessage.Should().Contain("multicast");
    }

    [Fact]
    public async Task Forwarding_SendsDatagramsOnUnchanged()
    {
        using var downstream = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var downstreamPort = ((IPEndPoint)downstream.Client.LocalEndPoint!).Port;
        var wsjtx = AddWsjtx("WSJT-X");
        wsjtx.ForwardTo = new List<string> { $"127.0.0.1:{downstreamPort}" };
        await _service.ReconcileAsync();

        var packet = WsjtxPacketBuilder.Heartbeat();
        await SendAsync(wsjtx.ListenPort, packet);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var received = await downstream.ReceiveAsync(cts.Token);
        received.Buffer.Should().Equal(packet);
    }

    [Fact]
    public async Task StatusChanges_AreBroadcastToClients()
    {
        var wsjtx = AddWsjtx("WSJT-X");
        await _service.ReconcileAsync();

        await SendAsync(wsjtx.ListenPort, LoggedQso("K1ABC"));
        await WaitUntilAsync(() => StatusOf(wsjtx).LastLogResult == "Logged", "QSO");

        _allClients.Verify(c => c.OnUdpIntegrationStatus(It.Is<UdpIntegrationStatusEvent>(s =>
            s.IntegrationId == wsjtx.Id && s.LastLoggedCallsign == "K1ABC")), Times.Once);
    }

    #endregion
}
