using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using MongoDB.Bson;
using Moq;
using Log4YM.Contracts.Api;
using Log4YM.Contracts.Events;
using Log4YM.Contracts.Models;
using Log4YM.Server.Core.Database;
using Log4YM.Server.Core.Database.LiteDb;
using Log4YM.Server.Hubs;
using Log4YM.Server.Services;
using Log4YM.Server.Tests.Fixtures;
using Xunit;

namespace Log4YM.Server.Tests.Tests.Services;

internal static class QsoServiceTestHub
{
    public static (Mock<IHubContext<LogHub, ILogHubClient>> Hub, Mock<ILogHubClient> All) Create()
    {
        var all = new Mock<ILogHubClient>();
        var clients = new Mock<IHubClients<ILogHubClient>>();
        clients.Setup(c => c.All).Returns(all.Object);
        var hub = new Mock<IHubContext<LogHub, ILogHubClient>>();
        hub.Setup(h => h.Clients).Returns(clients.Object);
        return (hub, all);
    }

    public static Qso Qso(string call, DateTime when, string band = "20m", string mode = "FT8", string? submode = null) => new()
    {
        Callsign = call,
        QsoDate = when,
        TimeOn = when.ToString("HHmmss"),
        Band = band,
        Mode = mode,
        AdifExtra = submode == null ? null : new BsonDocument("submode", submode),
    };
}

[Trait("Category", "Unit")]
public class QsoServiceTests
{
    private readonly Mock<IQsoRepository> _repo = new();
    private readonly Mock<ISpotStatusService> _spotStatus = new();
    private readonly Mock<ILogHubClient> _allClients;
    private readonly QsoService _service;

    public QsoServiceTests()
    {
        _repo.Setup(r => r.CreateAsync(It.IsAny<Qso>()))
            .ReturnsAsync((Qso q) => { q.Id = "id-1"; return q; });

        var (hub, all) = QsoServiceTestHub.Create();
        _allClients = all;
        _service = new QsoService(_repo.Object, hub.Object, _spotStatus.Object);
    }

    [Fact]
    public async Task CreateFromQsoAsync_SavesUppercasedQso()
    {
        var qso = QsoServiceTestHub.Qso("k1abc", new DateTime(2026, 12, 12, 20, 15, 0, DateTimeKind.Utc));

        var result = await _service.CreateFromQsoAsync(qso);

        result.Id.Should().Be("id-1");
        result.Callsign.Should().Be("K1ABC");
        _repo.Verify(r => r.CreateAsync(It.Is<Qso>(q => q.Callsign == "K1ABC")), Times.Once);
    }

    [Fact]
    public async Task CreateFromQsoAsync_BroadcastsQsoLoggedWithGrid()
    {
        var qso = QsoServiceTestHub.Qso("K1ABC", new DateTime(2026, 12, 12, 20, 15, 0, DateTimeKind.Utc));
        qso.Grid = "FN42";

        await _service.CreateFromQsoAsync(qso);

        _allClients.Verify(c => c.OnQsoLogged(It.Is<QsoLoggedEvent>(e =>
            e.Id == "id-1" && e.Callsign == "K1ABC" && e.Grid == "FN42")), Times.Once);
    }

    [Fact]
    public async Task CreateFromQsoAsync_UpdatesSpotStatusCache()
    {
        var qso = QsoServiceTestHub.Qso("K1ABC", DateTime.UtcNow);
        qso.Country = "United States";

        await _service.CreateFromQsoAsync(qso);

        _spotStatus.Verify(s => s.OnQsoLogged("K1ABC", "United States", "20m", "FT8"), Times.Once);
    }

    [Fact]
    public async Task CreateAsync_StillBroadcastsAndUpdatesSpotStatus()
    {
        await _service.CreateAsync(new CreateQsoRequest("w1aw", DateTime.UtcNow, "1200", "40m", "CW", Grid: "FN31"));

        _repo.Verify(r => r.CreateAsync(It.Is<Qso>(q => q.Callsign == "W1AW" && q.Station!.Grid == "FN31")), Times.Once);
        _allClients.Verify(c => c.OnQsoLogged(It.Is<QsoLoggedEvent>(e => e.Callsign == "W1AW" && e.Grid == "FN31")), Times.Once);
        _spotStatus.Verify(s => s.OnQsoLogged("W1AW", It.IsAny<string?>(), "40m", "CW"), Times.Once);
    }

    [Fact]
    public async Task CreateAsync_CompletesBeforeSaving()
    {
        var completion = new Mock<IQsoCompletionService>();
        completion.Setup(c => c.CompleteAsync(It.IsAny<Qso>()))
            .Callback<Qso>(q => q.Station!.Qth = "Boston")
            .Returns(Task.CompletedTask);
        var service = new QsoService(_repo.Object, QsoServiceTestHub.Create().Hub.Object, _spotStatus.Object, completion.Object);

        await service.CreateAsync(new CreateQsoRequest("k1abc", DateTime.UtcNow, "1200", "20m", "FT8"));

        completion.Verify(c => c.CompleteAsync(It.Is<Qso>(q => q.Callsign == "K1ABC")), Times.Once);
        _repo.Verify(r => r.CreateAsync(It.Is<Qso>(q => q.Station!.Qth == "Boston")), Times.Once);
    }

    [Fact]
    public async Task CreateFromQsoAsync_CompletesBeforeSaving()
    {
        var completion = new Mock<IQsoCompletionService>();
        completion.Setup(c => c.CompleteAsync(It.IsAny<Qso>()))
            .Callback<Qso>(q => q.Name = "Robert Smith")
            .Returns(Task.CompletedTask);
        var service = new QsoService(_repo.Object, QsoServiceTestHub.Create().Hub.Object, _spotStatus.Object, completion.Object);

        await service.CreateFromQsoAsync(QsoServiceTestHub.Qso("k1abc", DateTime.UtcNow));

        _repo.Verify(r => r.CreateAsync(It.Is<Qso>(q => q.Callsign == "K1ABC" && q.Name == "Robert Smith")), Times.Once);
    }

    [Theory]
    [InlineData("MFSK", "FT4", "FT4")]
    [InlineData("FT8", null, "FT8")]
    [InlineData("MFSK", null, "MFSK")]
    public void EffectiveMode_PrefersSubmode(string mode, string? submode, string expected)
    {
        QsoService.EffectiveMode(QsoServiceTestHub.Qso("K1ABC", DateTime.UtcNow, mode: mode, submode: submode))
            .Should().Be(expected);
    }
}

/// <summary>
/// Duplicate detection runs against a real LiteDB repository, because it depends on how the
/// repository's search treats callsign and date filters.
/// </summary>
[Trait("Category", "Integration")]
public class QsoServiceDuplicateTests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 12, 12, 20, 15, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(2);

    private readonly LiteDbTestFixture _fixture = new();
    private readonly LiteQsoRepository _repo;
    private readonly QsoService _service;

    public QsoServiceDuplicateTests()
    {
        _repo = new LiteQsoRepository(_fixture.Context);
        _service = new QsoService(_repo, QsoServiceTestHub.Create().Hub.Object);
    }

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task FindDuplicateAsync_EmptyLog_ReturnsNull()
    {
        (await _service.FindDuplicateAsync(QsoServiceTestHub.Qso("K1ABC", T0), Window)).Should().BeNull();
    }

    [Fact]
    public async Task FindDuplicateAsync_SameQsoWithinWindow_ReturnsExisting()
    {
        var existing = await _repo.CreateAsync(QsoServiceTestHub.Qso("K1ABC", T0));

        var match = await _service.FindDuplicateAsync(QsoServiceTestHub.Qso("K1ABC", T0.AddSeconds(90)), Window);

        match.Should().NotBeNull();
        match!.Id.Should().Be(existing.Id);
    }

    [Fact]
    public async Task FindDuplicateAsync_OutsideWindow_ReturnsNull()
    {
        await _repo.CreateAsync(QsoServiceTestHub.Qso("K1ABC", T0));

        (await _service.FindDuplicateAsync(QsoServiceTestHub.Qso("K1ABC", T0.AddMinutes(5)), Window)).Should().BeNull();
    }

    [Fact]
    public async Task FindDuplicateAsync_DifferentBand_ReturnsNull()
    {
        await _repo.CreateAsync(QsoServiceTestHub.Qso("K1ABC", T0, band: "40m"));

        (await _service.FindDuplicateAsync(QsoServiceTestHub.Qso("K1ABC", T0), Window)).Should().BeNull();
    }

    [Fact]
    public async Task FindDuplicateAsync_DifferentMode_ReturnsNull()
    {
        await _repo.CreateAsync(QsoServiceTestHub.Qso("K1ABC", T0, mode: "FT4"));

        (await _service.FindDuplicateAsync(QsoServiceTestHub.Qso("K1ABC", T0), Window)).Should().BeNull();
    }

    [Fact]
    public async Task FindDuplicateAsync_CallsignThatOnlyContainsOther_ReturnsNull()
    {
        // The repository search matches by substring; K1ABCD must not count as K1ABC
        await _repo.CreateAsync(QsoServiceTestHub.Qso("K1ABCD", T0));

        (await _service.FindDuplicateAsync(QsoServiceTestHub.Qso("K1ABC", T0), Window)).Should().BeNull();
    }

    [Fact]
    public async Task FindDuplicateAsync_ManualFt4MatchesAdifMfskFt4()
    {
        // Logged by hand in the Log Entry panel as FT4, then reported by WSJT-X as MFSK/FT4
        await _repo.CreateAsync(QsoServiceTestHub.Qso("K1ABC", T0, mode: "FT4"));

        var match = await _service.FindDuplicateAsync(
            QsoServiceTestHub.Qso("K1ABC", T0.AddSeconds(30), mode: "MFSK", submode: "FT4"), Window);

        match.Should().NotBeNull();
    }

    [Fact]
    public async Task FindDuplicateAsync_AcrossMidnight_FindsMatch()
    {
        var beforeMidnight = new DateTime(2026, 12, 12, 23, 59, 30, DateTimeKind.Utc);
        await _repo.CreateAsync(QsoServiceTestHub.Qso("K1ABC", beforeMidnight));

        var match = await _service.FindDuplicateAsync(
            QsoServiceTestHub.Qso("K1ABC", beforeMidnight.AddMinutes(1)), Window);

        match.Should().NotBeNull();
    }
}
