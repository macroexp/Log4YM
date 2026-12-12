using FluentAssertions;
using Log4YM.Contracts.Models;
using Log4YM.Server.Core.Database.LiteDb;
using Log4YM.Server.Tests.Fixtures;
using Xunit;

namespace Log4YM.Server.Tests.Tests.Database.LiteDb;

[Trait("Category", "Integration")]
public class LiteSettingsRepositoryTests : IDisposable
{
    private readonly LiteDbTestFixture _fixture;
    private readonly LiteSettingsRepository _repo;

    public LiteSettingsRepositoryTests()
    {
        _fixture = new LiteDbTestFixture();
        _repo = new LiteSettingsRepository(_fixture.Context);
    }

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task GetAsync_WhenEmpty_ReturnsNull()
    {
        var result = await _repo.GetAsync("default");
        result.Should().BeNull();
    }

    [Fact]
    public async Task UpsertAsync_InsertsNewDocument()
    {
        var settings = new UserSettings { Id = "default" };
        settings.Station.Callsign = "W1AW";

        await _repo.UpsertAsync(settings);

        var result = await _repo.GetAsync("default");
        result.Should().NotBeNull();
        result!.Station.Callsign.Should().Be("W1AW");
    }

    [Fact]
    public async Task UpsertAsync_UpdatesExistingDocument()
    {
        var settings = new UserSettings { Id = "default" };
        settings.Station.Callsign = "W1AW";
        await _repo.UpsertAsync(settings);

        settings.Station.Callsign = "VE3ABC";
        await _repo.UpsertAsync(settings);

        var result = await _repo.GetAsync("default");
        result!.Station.Callsign.Should().Be("VE3ABC");
    }

    [Fact]
    public async Task UpsertAsync_SetsUpdatedAt()
    {
        var before = DateTime.UtcNow.AddSeconds(-1);
        var settings = new UserSettings { Id = "default" };

        var upserted = await _repo.UpsertAsync(settings);

        upserted.UpdatedAt.Should().BeAfter(before);
    }

    [Fact]
    public async Task UpsertAsync_SupportsCustomId()
    {
        var settings = new UserSettings { Id = "custom-id" };
        settings.Station.Callsign = "K1TTT";
        await _repo.UpsertAsync(settings);

        var result = await _repo.GetAsync("custom-id");
        result.Should().NotBeNull();
        result!.Station.Callsign.Should().Be("K1TTT");
    }

    [Fact]
    public async Task GetAsync_WhenIdNotFound_ReturnsNull()
    {
        var result = await _repo.GetAsync("nonexistent-id");
        result.Should().BeNull();
    }

    [Fact]
    public async Task UpsertAsync_PreservesNestedSettings()
    {
        var settings = new UserSettings { Id = "default" };
        settings.Qrz.Username = "testuser";
        settings.Qrz.Enabled = true;
        settings.Appearance.Theme = "light";

        await _repo.UpsertAsync(settings);

        var result = await _repo.GetAsync("default");
        result!.Qrz.Username.Should().Be("testuser");
        result.Qrz.Enabled.Should().BeTrue();
        result.Appearance.Theme.Should().Be("light");
    }

    [Fact]
    public async Task UpsertAsync_PersistsGridStates()
    {
        var settings = new UserSettings { Id = "default" };
        settings.GridStates = new Dictionary<string, string>
        {
            ["logHistory"] = "[{\"colId\":\"callsign\",\"width\":120,\"hide\":false}]",
            ["cluster"] = "[{\"colId\":\"dxCall\",\"width\":110}]",
        };

        await _repo.UpsertAsync(settings);

        var result = await _repo.GetAsync("default");
        result!.GridStates.Should().NotBeNull();
        result.GridStates.Should().HaveCount(2);
        result.GridStates!["logHistory"].Should().Contain("callsign");
        result.GridStates["cluster"].Should().Contain("dxCall");
    }

    [Fact]
    public async Task UpsertAsync_UpdatesGridStateForSingleTable()
    {
        var settings = new UserSettings { Id = "default" };
        settings.GridStates = new Dictionary<string, string>
        {
            ["logHistory"] = "[{\"colId\":\"callsign\",\"width\":120}]",
        };
        await _repo.UpsertAsync(settings);

        // Update with an additional table
        settings.GridStates["pota"] = "[{\"colId\":\"activator\",\"width\":100}]";
        await _repo.UpsertAsync(settings);

        var result = await _repo.GetAsync("default");
        result!.GridStates.Should().HaveCount(2);
        result.GridStates!["logHistory"].Should().Contain("callsign");
        result.GridStates["pota"].Should().Contain("activator");
    }

    [Fact]
    public async Task GetAsync_ReturnsNullGridStates_WhenNotSet()
    {
        var settings = new UserSettings { Id = "default" };
        await _repo.UpsertAsync(settings);

        var result = await _repo.GetAsync("default");
        result!.GridStates.Should().BeNull();
    }

    [Fact]
    public async Task UpsertAsync_PersistsUdpIntegrations()
    {
        var settings = new UserSettings { Id = "default" };
        settings.UdpIntegrations.Add(new UdpIntegrationConfig
        {
            Id = "rig1",
            Name = "WSJT-X Rig 1",
            Enabled = true,
            ListenPort = 2238,
            MulticastEnabled = true,
            MulticastAddress = "239.255.0.1",
            ForwardTo = new List<string> { "127.0.0.1:2333" },
            Wsjtx = new WsjtxOptions { LogMode = WsjtxLogMode.Prefill },
        });
        settings.UdpIntegrations.Add(new UdpIntegrationConfig { Id = "rig2", Name = "WSJT-X Rig 2", ListenPort = 2239 });
        await _repo.UpsertAsync(settings);

        var result = await _repo.GetAsync("default");
        result!.UdpIntegrations.Should().HaveCount(2);
        var rig1 = result.UdpIntegrations[0];
        rig1.Id.Should().Be("rig1");
        rig1.Type.Should().Be(UdpIntegrationType.Wsjtx);
        rig1.Name.Should().Be("WSJT-X Rig 1");
        rig1.Enabled.Should().BeTrue();
        rig1.ListenPort.Should().Be(2238);
        rig1.MulticastEnabled.Should().BeTrue();
        rig1.MulticastAddress.Should().Be("239.255.0.1");
        rig1.ForwardTo.Should().Equal("127.0.0.1:2333");
        rig1.Wsjtx!.LogMode.Should().Be(WsjtxLogMode.Prefill);
        result.UdpIntegrations[1].Id.Should().Be("rig2");
        result.UdpIntegrations[1].Wsjtx.Should().BeNull();
    }

    [Fact]
    public async Task UpsertAsync_RemovingAnIntegration_IsPersisted()
    {
        var settings = new UserSettings { Id = "default" };
        settings.UdpIntegrations.Add(new UdpIntegrationConfig { Id = "rig1" });
        settings.UdpIntegrations.Add(new UdpIntegrationConfig { Id = "rig2" });
        await _repo.UpsertAsync(settings);

        settings.UdpIntegrations.RemoveAt(0);
        await _repo.UpsertAsync(settings);

        var result = await _repo.GetAsync("default");
        result!.UdpIntegrations.Select(i => i.Id).Should().Equal("rig2");
    }

    [Fact]
    public async Task GetAsync_SettingsSavedBeforeIntegrationsExisted_GetEmptyList()
    {
        // Simulate a settings document written by an older Log4YM version
        var doc = new LiteDB.BsonDocument { ["_id"] = "default", ["Station"] = new LiteDB.BsonDocument() };
        _fixture.Context.Database.GetCollection("settings").Upsert(doc);

        var result = await _repo.GetAsync("default");
        result!.UdpIntegrations.Should().NotBeNull().And.BeEmpty();
    }
}
