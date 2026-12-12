using Microsoft.AspNetCore.SignalR;
using TabDeck.Hubs;

namespace TabDeck.Services;

/// <summary>
/// Periodically broadcasts PC telemetry and local AI usage updates to connected tablets.
/// </summary>
public sealed class TelemetryBroadcaster : BackgroundService
{
    private readonly IHubContext<DeckHub> _hub;
    private readonly SystemTelemetryService _telemetry;
    private readonly AiUsageService _usage;
    private int _tickCount;

    public TelemetryBroadcaster(
        IHubContext<DeckHub> hub,
        SystemTelemetryService telemetry,
        AiUsageService usage)
    {
        _hub = hub;
        _telemetry = telemetry;
        _usage = usage;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Initial warm-up sample so CPU diff isn't 0 on the first push
        _telemetry.Capture();

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var telemetry = _telemetry.Capture();
                await _hub.Clients.All.SendAsync("TelemetryUpdated", telemetry, stoppingToken);

                _tickCount++;
                if (_tickCount % 5 == 0) // Every ~10s refresh Claude/Gemini logs
                {
                    var usage = await _usage.GetUsageSnapshotAsync(forceRefresh: true, ct: stoppingToken);
                    await _hub.Clients.All.SendAsync("UsageUpdated", usage, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                // Keep broadcaster alive on transient errors
            }
        }
    }
}
