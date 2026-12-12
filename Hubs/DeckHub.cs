using Microsoft.AspNetCore.SignalR;
using TabDeck.Models;
using TabDeck.Services;

namespace TabDeck.Hubs;

public sealed class DeckHub : Hub
{
    private readonly SystemTelemetryService _telemetry;
    private readonly AiUsageService _usage;
    private readonly WindowsAudioService _audio;
    private readonly DeckConfigService _deckConfig;
    private readonly ActionExecutorService _executor;

    public DeckHub(
        SystemTelemetryService telemetry,
        AiUsageService usage,
        WindowsAudioService audio,
        DeckConfigService deckConfig,
        ActionExecutorService executor)
    {
        _telemetry = telemetry;
        _usage = usage;
        _audio = audio;
        _deckConfig = deckConfig;
        _executor = executor;
    }

    public override async Task OnConnectedAsync()
    {
        await Clients.Caller.SendAsync("TelemetryUpdated", _telemetry.Capture());
        var snapshot = await _usage.GetUsageSnapshotAsync();
        await Clients.Caller.SendAsync("UsageUpdated", snapshot);
        await base.OnConnectedAsync();
    }

    public async Task<AudioState> SetVolume(int level)
    {
        var state = _audio.SetVolume(level);
        await Clients.All.SendAsync("AudioUpdated", state);
        return state;
    }

    public async Task<AudioState> ToggleMute()
    {
        var state = _audio.SetMute(null);
        await Clients.All.SendAsync("AudioUpdated", state);
        return state;
    }

    public async Task<ActionExecutionResult> ExecuteButton(string buttonId)
    {
        var btn = await _deckConfig.FindButtonAsync(buttonId);
        if (btn is null)
        {
            return new ActionExecutionResult { Success = false, Message = "Botão não encontrado." };
        }

        var result = await _executor.ExecuteAsync(btn.Action);
        if (btn.Action.Type.Equals("media", StringComparison.OrdinalIgnoreCase))
        {
            await Clients.All.SendAsync("AudioUpdated", _audio.GetState());
        }

        return result;
    }
}
