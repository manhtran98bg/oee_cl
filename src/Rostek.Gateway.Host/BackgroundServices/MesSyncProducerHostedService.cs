using Microsoft.Extensions.Options;
using Rostek.Gateway.Application.MesSync;
using Rostek.Gateway.Host.Options;

namespace Rostek.Gateway.Host.BackgroundServices;

public sealed class MesSyncProducerHostedService(
    IOptions<MesSyncOptions> mesSyncOptions,
    IOptions<GatewayOptions> gatewayOptions,
    IServiceScopeFactory scopeFactory,
    ILogger<MesSyncProducerHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var current = mesSyncOptions.Value;
        if (!current.Enabled)
        {
            logger.LogInformation("MES sync is disabled");
            return;
        }

        var interval = TimeSpan.FromMilliseconds(Math.Max(1000, current.SyncIntervalMs));
        logger.LogInformation(
            "MES OEE local processing started. SyncIntervalMs={SyncIntervalMs}, RequireProductionContext={RequireProductionContext}, RealtimeSnapshotsEnabled={RealtimeSnapshotsEnabled}, MachineStateEventsEnabled={MachineStateEventsEnabled}, ProductionMetricsEnabled={ProductionMetricsEnabled}",
            (int)interval.TotalMilliseconds,
            current.RequireProductionContext,
            current.RealtimeSnapshotsEnabled,
            current.MachineStateEventsEnabled,
            current.ProductionMetricsEnabled);

        using var timer = new PeriodicTimer(interval);
        while (!stoppingToken.IsCancellationRequested)
        {
            await RunOnceAsync(stoppingToken);
            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken))
                {
                    break;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task RunOnceAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var realtimeSyncService = scope.ServiceProvider.GetRequiredService<IRealtimeSnapshotSyncService>();
            await realtimeSyncService.SyncAsync(gatewayOptions.Value.GatewayId, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "MES sync cycle failed");
        }
    }
}
