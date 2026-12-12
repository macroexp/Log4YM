using Log4YM.Contracts.Events;
using Log4YM.Contracts.Models;

namespace Log4YM.Server.Services.Udp;

/// <summary>
/// Decodes and acts on datagrams for one <see cref="UdpIntegrationType"/>. Supporting a new
/// program means adding an implementation of this and registering it in DI; sockets,
/// multicast, forwarding, port conflicts and status reporting are handled by the
/// listener and <see cref="UdpIntegrationService"/>.
/// </summary>
public interface IUdpProtocol
{
    UdpIntegrationType Type { get; }

    /// <summary>Called for every datagram received on an integration of this type.</summary>
    Task ProcessAsync(IUdpIntegrationContext context, byte[] datagram);
}

/// <summary>What a protocol can see and update for the integration it is serving.</summary>
public interface IUdpIntegrationContext
{
    /// <summary>The integration's current configuration (options may change while running).</summary>
    UdpIntegrationConfig Config { get; }

    UdpIntegrationStatusEvent Status { get; }

    /// <summary>Change the integration's status. Clients are told at the next publish.</summary>
    void UpdateStatus(Func<UdpIntegrationStatusEvent, UdpIntegrationStatusEvent> update);

    /// <summary>Push the status to clients now if it changed (e.g. after a QSO was logged).</summary>
    Task PublishStatusAsync();
}
