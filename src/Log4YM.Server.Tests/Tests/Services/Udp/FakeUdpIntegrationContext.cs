using Log4YM.Contracts.Events;
using Log4YM.Contracts.Models;
using Log4YM.Server.Services.Udp;

namespace Log4YM.Server.Tests.Tests.Services.Udp;

/// <summary>In-memory <see cref="IUdpIntegrationContext"/> for testing protocols without sockets.</summary>
internal sealed class FakeUdpIntegrationContext : IUdpIntegrationContext
{
    public FakeUdpIntegrationContext(UdpIntegrationConfig? config = null)
    {
        Config = config ?? new UdpIntegrationConfig { Name = "Shack WSJT-X", Enabled = true };
        Status = UdpIntegrationListener.IdleStatus(Config) with { Listening = true };
    }

    public UdpIntegrationConfig Config { get; }
    public UdpIntegrationStatusEvent Status { get; private set; }
    public List<UdpIntegrationStatusEvent> Published { get; } = new();

    public void UpdateStatus(Func<UdpIntegrationStatusEvent, UdpIntegrationStatusEvent> update) => Status = update(Status);

    public Task PublishStatusAsync()
    {
        Published.Add(Status);
        return Task.CompletedTask;
    }
}
