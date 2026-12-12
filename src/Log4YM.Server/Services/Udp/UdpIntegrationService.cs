using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using Log4YM.Contracts.Events;
using Log4YM.Contracts.Models;
using Log4YM.Server.Core.Database;
using Log4YM.Server.Hubs;

namespace Log4YM.Server.Services.Udp;

/// <summary>
/// Runs one <see cref="UdpIntegrationListener"/> per enabled entry in
/// <see cref="UserSettings.UdpIntegrations"/>, and keeps them in step with settings:
/// added integrations start, removed or disabled ones stop, and socket changes (port,
/// multicast) restart only the affected listener.
/// </summary>
public class UdpIntegrationService : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    private readonly ILogger<UdpIntegrationService> _logger;
    private readonly IHubContext<LogHub, ILogHubClient> _hubContext;
    private readonly IServiceProvider _serviceProvider;
    private readonly Dictionary<UdpIntegrationType, IUdpProtocol> _protocols;

    private readonly ConcurrentDictionary<string, UdpIntegrationListener> _listeners = new();
    private readonly ConcurrentDictionary<string, UdpIntegrationStatusEvent> _lastPublished = new();
    private readonly SemaphoreSlim _reconcileLock = new(1, 1);

    /// <summary>Statuses in settings order, for integrations without a listener as well.</summary>
    private IReadOnlyList<UdpIntegrationStatusEvent> _idleStatuses = Array.Empty<UdpIntegrationStatusEvent>();
    private IReadOnlyList<string> _order = Array.Empty<string>();

    public UdpIntegrationService(
        ILogger<UdpIntegrationService> logger,
        IHubContext<LogHub, ILogHubClient> hubContext,
        IServiceProvider serviceProvider,
        IEnumerable<IUdpProtocol> protocols)
    {
        _logger = logger;
        _hubContext = hubContext;
        _serviceProvider = serviceProvider;
        _protocols = protocols.ToDictionary(p => p.Type);
    }

    /// <summary>Current status of every configured integration, in settings order.</summary>
    public IReadOnlyList<UdpIntegrationStatusEvent> GetStatuses()
    {
        var idle = _idleStatuses.ToDictionary(s => s.IntegrationId);
        var result = new List<UdpIntegrationStatusEvent>();
        foreach (var id in _order)
        {
            if (_listeners.TryGetValue(id, out var listener)) result.Add(listener.Status);
            else if (idle.TryGetValue(id, out var status)) result.Add(status);
        }
        return result;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("UDP integration service starting");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ReconcileAsync();
                await PublishChangedAsync();
                await Task.Delay(PollInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "UDP integration service error, retrying in 5s");
                await Task.Delay(PollInterval, stoppingToken);
            }
        }

        await StopAllAsync();
        _logger.LogInformation("UDP integration service stopped");
    }

    /// <summary>Read settings and start, stop or restart listeners to match.</summary>
    internal async Task ReconcileAsync()
    {
        var configs = await ReadIntegrationsAsync();
        if (configs == null) return; // settings unavailable: leave things as they are

        await _reconcileLock.WaitAsync();
        try
        {
            await ApplyAsync(configs);
        }
        finally
        {
            _reconcileLock.Release();
        }
    }

    private async Task ApplyAsync(List<UdpIntegrationConfig> configs)
    {
        var wanted = new Dictionary<string, UdpIntegrationConfig>();
        var idle = new List<UdpIntegrationStatusEvent>();
        var portOwners = new Dictionary<int, UdpIntegrationConfig>();

        foreach (var config in configs)
        {
            if (string.IsNullOrWhiteSpace(config.Id) || wanted.ContainsKey(config.Id)) continue;

            if (!config.Enabled)
            {
                idle.Add(UdpIntegrationListener.IdleStatus(config));
                continue;
            }

            if (!_protocols.ContainsKey(config.Type))
            {
                idle.Add(UdpIntegrationListener.IdleStatus(config, $"Unsupported integration type '{config.Type}'"));
                continue;
            }

            // Two of our own listeners on one port would split the traffic between them.
            if (portOwners.TryGetValue(config.ListenPort, out var owner))
            {
                idle.Add(UdpIntegrationListener.IdleStatus(config,
                    $"UDP port {config.ListenPort} is already used by '{owner.Name}'. Give each integration its own port."));
                continue;
            }

            portOwners[config.ListenPort] = config;
            wanted[config.Id] = config;
        }

        // Stop listeners that were removed, disabled, or lost their port to another integration.
        // Done before starting new ones so a port moved between integrations is free.
        foreach (var id in _listeners.Keys.Where(id => !wanted.ContainsKey(id)).ToList())
        {
            await _listeners[id].DisposeAsync();
            _listeners.TryRemove(id, out _);
        }

        foreach (var (id, config) in wanted)
        {
            if (_listeners.TryGetValue(id, out var existing) &&
                UdpIntegrationListener.RequiresRestart(existing.Config, config))
            {
                await existing.DisposeAsync();
                _listeners.TryRemove(id, out _);
            }
        }

        foreach (var (id, config) in wanted)
        {
            if (_listeners.TryGetValue(id, out var listener))
            {
                listener.UpdateConfig(config);
            }
            else
            {
                listener = new UdpIntegrationListener(config, _protocols[config.Type], _logger, PublishAsync);
                _listeners[id] = listener;
            }

            // Also retries listeners whose port was busy last time
            listener.TryStart();
        }

        _idleStatuses = idle;
        _order = configs.Select(c => c.Id).Distinct().ToList();
        foreach (var id in _lastPublished.Keys.Where(id => !_order.Contains(id)).ToList())
        {
            _lastPublished.TryRemove(id, out _);
        }
    }

    private async Task PublishChangedAsync()
    {
        foreach (var status in GetStatuses())
        {
            await PublishAsync(status);
        }
    }

    /// <summary>Send a status to all clients if it differs from the last one sent.</summary>
    private async Task PublishAsync(UdpIntegrationStatusEvent status)
    {
        if (_lastPublished.TryGetValue(status.IntegrationId, out var last) && last == status) return;
        _lastPublished[status.IntegrationId] = status;
        try
        {
            await _hubContext.Clients.All.OnUdpIntegrationStatus(status);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to broadcast UDP integration status");
        }
    }

    private async Task<List<UdpIntegrationConfig>?> ReadIntegrationsAsync()
    {
        try
        {
            using var scope = _serviceProvider.CreateScope();
            var settingsRepo = scope.ServiceProvider.GetRequiredService<ISettingsRepository>();
            var settings = await settingsRepo.GetAsync();
            return settings?.UdpIntegrations ?? new List<UdpIntegrationConfig>();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to read UDP integration settings");
            return null;
        }
    }

    internal async Task StopAllAsync()
    {
        await _reconcileLock.WaitAsync();
        try
        {
            foreach (var listener in _listeners.Values)
            {
                await listener.DisposeAsync();
            }
            _listeners.Clear();
        }
        finally
        {
            _reconcileLock.Release();
        }
    }

    public override void Dispose()
    {
        StopAllAsync().GetAwaiter().GetResult();
        _reconcileLock.Dispose();
        base.Dispose();
    }
}
