using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Log4YM.Contracts.Events;
using Log4YM.Contracts.Models;

namespace Log4YM.Server.Services.Udp;

/// <summary>
/// The socket for one enabled UDP integration: binds the port (joining multicast if set),
/// forwards every datagram to the configured endpoints, and hands it to the integration's
/// <see cref="IUdpProtocol"/>.
/// </summary>
public sealed class UdpIntegrationListener : IUdpIntegrationContext, IAsyncDisposable
{
    private readonly IUdpProtocol _protocol;
    private readonly ILogger _logger;
    private readonly Func<UdpIntegrationStatusEvent, Task> _publish;

    private UdpClient? _udpClient;
    private UdpClient? _forwardClient;
    private CancellationTokenSource? _cts;
    private Task? _receiveLoop;
    private List<IPEndPoint> _forwardEndpoints = new();
    private UdpIntegrationConfig _config;
    private UdpIntegrationStatusEvent _status;

    public UdpIntegrationListener(
        UdpIntegrationConfig config,
        IUdpProtocol protocol,
        ILogger logger,
        Func<UdpIntegrationStatusEvent, Task> publish)
    {
        _config = Copy(config);
        _protocol = protocol;
        _logger = logger;
        _publish = publish;
        _status = IdleStatus(config) with { Enabled = true };
        _forwardEndpoints = ResolveForwardEndpoints(config.ForwardTo, config.ListenPort, logger);
    }

    public UdpIntegrationConfig Config => Volatile.Read(ref _config);
    public UdpIntegrationStatusEvent Status => Volatile.Read(ref _status);
    public bool IsListening => _udpClient != null;

    public void UpdateStatus(Func<UdpIntegrationStatusEvent, UdpIntegrationStatusEvent> update) =>
        Volatile.Write(ref _status, update(Volatile.Read(ref _status)));

    public Task PublishStatusAsync() => _publish(Status);

    /// <summary>Status for an integration that is configured but has no listener (disabled or in conflict).</summary>
    public static UdpIntegrationStatusEvent IdleStatus(UdpIntegrationConfig config, string? error = null) => new(
        IntegrationId: config.Id,
        Name: config.Name,
        Type: config.Type,
        Enabled: config.Enabled,
        Listening: false,
        Port: config.ListenPort,
        Multicast: config.MulticastEnabled,
        ErrorMessage: error,
        ClientId: null,
        ClientVersion: null,
        LastMessageUtc: null,
        LastLoggedCallsign: null,
        LastLogResult: null);

    /// <summary>
    /// True when the change needs a new socket. Other changes (name, forwarding, protocol
    /// options) are applied to the running listener by <see cref="UpdateConfig"/>.
    /// </summary>
    public static bool RequiresRestart(UdpIntegrationConfig current, UdpIntegrationConfig next) =>
        current.Type != next.Type
        || current.ListenPort != next.ListenPort
        || current.MulticastEnabled != next.MulticastEnabled
        || !string.Equals(current.MulticastAddress, next.MulticastAddress, StringComparison.Ordinal);

    public void UpdateConfig(UdpIntegrationConfig next)
    {
        var current = Config;
        if (!current.ForwardTo.SequenceEqual(next.ForwardTo))
        {
            _forwardEndpoints = ResolveForwardEndpoints(next.ForwardTo, next.ListenPort, _logger);
        }
        Volatile.Write(ref _config, Copy(next));
        UpdateStatus(s => s with { Name = next.Name });
    }

    /// <summary>
    /// Bind the socket and start receiving. Safe to call again after a failure (e.g. the
    /// port was busy and may be free now). Returns false if the socket could not be opened.
    /// </summary>
    public bool TryStart()
    {
        if (IsListening) return true;

        var config = Config;
        var error = Bind(config);
        UpdateStatus(s => s with { Listening = _udpClient != null, ErrorMessage = error });
        if (_udpClient == null) return false;

        _cts = new CancellationTokenSource();
        _receiveLoop = Task.Run(() => ReceiveLoopAsync(_udpClient, _cts.Token));
        return true;
    }

    private string? Bind(UdpIntegrationConfig config)
    {
        UdpClient? client = null;
        try
        {
            IPAddress? group = null;
            if (config.MulticastEnabled &&
                (!IPAddress.TryParse(config.MulticastAddress, out group) || !IsIPv4Multicast(group)))
            {
                return $"'{config.MulticastAddress}' is not an IPv4 multicast address (224.0.0.0 - 239.255.255.255)";
            }

            client = new UdpClient(AddressFamily.InterNetwork);
            if (group != null)
            {
                // Multicast is designed to be shared: let GridTracker / JTAlert bind the same port.
                // Not set for unicast, where it would let two programs silently split the traffic
                // (and on Windows, take over a port another program already has).
                client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            }
            client.Client.Bind(new IPEndPoint(IPAddress.Any, config.ListenPort));

            if (group != null)
            {
                JoinMulticastOnAllInterfaces(client, group);
            }

            _udpClient = client;
            _logger.LogInformation("{Integration}: listening on UDP port {Port}{Multicast}",
                config.Name, config.ListenPort,
                group != null ? $" (multicast {config.MulticastAddress})" : "");
            return null;
        }
        catch (Exception ex)
        {
            client?.Dispose();
            var message = ex is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse }
                ? $"UDP port {config.ListenPort} is already in use by another program. Use multicast, or forward from that program."
                : ex.Message;

            // Retried every few seconds; only log when the reason changes.
            if (message != Status.ErrorMessage)
            {
                _logger.LogWarning("{Integration}: cannot listen on UDP port {Port}: {Reason}",
                    config.Name, config.ListenPort, message);
            }
            return message;
        }
    }

    private async Task ReceiveLoopAsync(UdpClient client, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            UdpReceiveResult result;
            try
            {
                result = await client.ReceiveAsync(ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException ex)
            {
                _logger.LogDebug(ex, "{Integration}: UDP receive error", Config.Name);
                continue;
            }

            await ProcessDatagramAsync(result.Buffer);
        }
    }

    /// <summary>Forward, then decode one datagram. Never throws.</summary>
    internal async Task ProcessDatagramAsync(byte[] data)
    {
        await ForwardAsync(data);
        try
        {
            await _protocol.ProcessAsync(this, data);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "{Integration}: error processing datagram", Config.Name);
        }
    }

    private async Task ForwardAsync(byte[] data)
    {
        var endpoints = _forwardEndpoints;
        if (endpoints.Count == 0) return;

        _forwardClient ??= new UdpClient(AddressFamily.InterNetwork);
        foreach (var endpoint in endpoints)
        {
            try
            {
                await _forwardClient.SendAsync(data, data.Length, endpoint);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "{Integration}: failed to forward to {Endpoint}", Config.Name, endpoint);
            }
        }
    }

    /// <summary>
    /// Parse "host:port" entries. Entries that would send back to our own listen port on this
    /// machine are dropped, since they would loop forever.
    /// </summary>
    internal static List<IPEndPoint> ResolveForwardEndpoints(IEnumerable<string> entries, int listenPort, ILogger? logger = null)
    {
        var endpoints = new List<IPEndPoint>();
        foreach (var raw in entries)
        {
            var entry = raw?.Trim();
            if (string.IsNullOrEmpty(entry)) continue;

            var sep = entry.LastIndexOf(':');
            if (sep <= 0 || !int.TryParse(entry[(sep + 1)..], out var port) || port is < 1 or > 65535)
            {
                logger?.LogWarning("Ignoring forward address {Entry}: expected host:port", entry);
                continue;
            }

            var host = entry[..sep];
            if (!IPAddress.TryParse(host, out var address))
            {
                try
                {
                    address = Dns.GetHostAddresses(host)
                        .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
                }
                catch (Exception ex)
                {
                    logger?.LogWarning(ex, "Ignoring forward address {Entry}: cannot resolve host", entry);
                    continue;
                }
            }

            if (address == null) continue;

            if (port == listenPort && (IPAddress.IsLoopback(address) || IsLocalAddress(address)))
            {
                logger?.LogWarning("Ignoring forward address {Entry}: it is this integration's own port", entry);
                continue;
            }

            endpoints.Add(new IPEndPoint(address, port));
        }
        return endpoints;
    }

    internal static bool IsIPv4Multicast(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var first = address.GetAddressBytes()[0];
        return first is >= 224 and <= 239;
    }

    private static bool IsLocalAddress(IPAddress address)
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Any(u => u.Address.Equals(address));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Senders such as WSJT-X multicast on the interfaces chosen under "Outgoing interfaces",
    /// often including loopback, so join the group on every multicast-capable IPv4 interface.
    /// </summary>
    private void JoinMulticastOnAllInterfaces(UdpClient client, IPAddress group)
    {
        var joined = 0;
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (!nic.SupportsMulticast && nic.NetworkInterfaceType != NetworkInterfaceType.Loopback) continue;

                foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    try
                    {
                        client.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership,
                            new MulticastOption(group, ua.Address));
                        joined++;
                    }
                    catch (SocketException ex)
                    {
                        _logger.LogDebug(ex, "Could not join {Group} on {Address}", group, ua.Address);
                    }
                }
            }
        }
        catch (NetworkInformationException ex)
        {
            _logger.LogDebug(ex, "Could not enumerate network interfaces");
        }

        if (joined == 0)
        {
            client.JoinMulticastGroup(group);
        }
    }

    private static UdpIntegrationConfig Copy(UdpIntegrationConfig c) => new()
    {
        Id = c.Id,
        Type = c.Type,
        Name = c.Name,
        Enabled = c.Enabled,
        ListenPort = c.ListenPort,
        MulticastEnabled = c.MulticastEnabled,
        MulticastAddress = c.MulticastAddress,
        ForwardTo = c.ForwardTo.ToList(),
        Wsjtx = c.Wsjtx == null ? null : new WsjtxOptions
        {
            LogMode = c.Wsjtx.LogMode,
            FollowQsoInProgress = c.Wsjtx.FollowQsoInProgress,
        },
    };

    public async ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        _udpClient?.Close();
        _udpClient?.Dispose();
        _udpClient = null;
        if (_receiveLoop != null)
        {
            try { await _receiveLoop; } catch { /* stopping */ }
        }
        _cts?.Dispose();
        _forwardClient?.Dispose();
        _logger.LogInformation("{Integration}: listener stopped", Config.Name);
    }
}
