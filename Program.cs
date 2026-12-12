using Microsoft.AspNetCore.SignalR;
using TabDeck.Hubs;
using TabDeck.Models;
using TabDeck.Services;

var builder = WebApplication.CreateBuilder(args);

var port = builder.Configuration.GetValue("Server:Port", 5077);
var bindAddress = builder.Configuration.GetValue<string>("Server:BindAddress") ?? "0.0.0.0";
builder.WebHost.UseUrls($"http://{bindAddress}:{port}");

builder.Services.AddSignalR();
builder.Services.AddSingleton<WindowsAudioService>();
builder.Services.AddSingleton<KeyboardMacroService>();
builder.Services.AddSingleton<SystemTelemetryService>();
builder.Services.AddSingleton<DeckConfigService>();
builder.Services.AddSingleton<ActionExecutorService>();
builder.Services.AddSingleton<AiUsageService>();
builder.Services.AddHostedService<TelemetryBroadcaster>();

var app = builder.Build();

// Optional PIN check middleware for /api/* and /hubs/* when Security:Pin is configured
var configuredPin = builder.Configuration["Security:Pin"];
if (!string.IsNullOrWhiteSpace(configuredPin))
{
    app.Use(async (ctx, next) =>
    {
        var path = ctx.Request.Path.Value ?? string.Empty;
        if ((path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) &&
             !path.Equals("/api/auth/status", StringComparison.OrdinalIgnoreCase)) ||
            path.StartsWith("/hubs/", StringComparison.OrdinalIgnoreCase))
        {
            var pinHeader = ctx.Request.Headers["X-TabDeck-Pin"].FirstOrDefault()
                            ?? ctx.Request.Query["pin"].FirstOrDefault();
            if (!string.Equals(pinHeader, configuredPin, StringComparison.Ordinal))
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await ctx.Response.WriteAsJsonAsync(new { error = "PIN inválido ou ausente." });
                return;
            }
        }
        await next();
    });
}

app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        var name = ctx.File.Name;
        if (name.Equals("sw.js", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Context.Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
        }
    }
});

app.MapGet("/api/auth/status", () => Results.Ok(new
{
    pinRequired = !string.IsNullOrWhiteSpace(configuredPin)
}));

app.MapGet("/api/system", (SystemTelemetryService telemetry) => Results.Ok(telemetry.Capture()));

app.MapGet("/api/deck", async (DeckConfigService deck, SystemTelemetryService telemetry) =>
{
    var config = await deck.GetConfigAsync();
    return Results.Ok(new
    {
        config,
        lanUrls = telemetry.GetLanUrls(),
        port
    });
});

app.MapPut("/api/deck", async (DeckConfig config, DeckConfigService deck, IHubContext<DeckHub> hub) =>
{
    var saved = await deck.SaveConfigAsync(config);
    await hub.Clients.All.SendAsync("DeckUpdated", saved);
    return Results.Ok(saved);
});

app.MapPost("/api/actions/execute/{buttonId}", async (
    string buttonId,
    DeckConfigService deck,
    ActionExecutorService executor,
    WindowsAudioService audio,
    IHubContext<DeckHub> hub,
    CancellationToken ct) =>
{
    var btn = await deck.FindButtonAsync(buttonId);
    if (btn is null)
    {
        return Results.NotFound(new ActionExecutionResult { Success = false, Message = "Botão não encontrado." });
    }

    var result = await executor.ExecuteAsync(btn.Action, ct);
    if (btn.Action.Type.Equals("media", StringComparison.OrdinalIgnoreCase))
    {
        await hub.Clients.All.SendAsync("AudioUpdated", audio.GetState(), ct);
    }

    return Results.Ok(result);
});

app.MapPost("/api/actions/run", async (
    DeckAction action,
    ActionExecutorService executor,
    WindowsAudioService audio,
    IHubContext<DeckHub> hub,
    CancellationToken ct) =>
{
    var result = await executor.ExecuteAsync(action, ct);
    if (action.Type.Equals("media", StringComparison.OrdinalIgnoreCase))
    {
        await hub.Clients.All.SendAsync("AudioUpdated", audio.GetState(), ct);
    }
    return Results.Ok(result);
});

app.MapPost("/api/audio/volume", async (VolumeRequest req, WindowsAudioService audio, IHubContext<DeckHub> hub) =>
{
    var state = audio.SetVolume(req.Level);
    await hub.Clients.All.SendAsync("AudioUpdated", state);
    return Results.Ok(state);
});

app.MapPost("/api/audio/mute", async (MuteRequest? req, WindowsAudioService audio, IHubContext<DeckHub> hub) =>
{
    var state = audio.SetMute(req?.Muted);
    await hub.Clients.All.SendAsync("AudioUpdated", state);
    return Results.Ok(state);
});

app.MapPost("/api/media/{command}", async (string command, WindowsAudioService audio, IHubContext<DeckHub> hub) =>
{
    var state = audio.SendMediaCommand(command);
    await hub.Clients.All.SendAsync("AudioUpdated", state);
    return Results.Ok(state);
});

app.MapGet("/api/usage", async (bool? refresh, AiUsageService usage, CancellationToken ct) =>
{
    var snapshot = await usage.GetUsageSnapshotAsync(refresh == true, ct);
    return Results.Ok(snapshot);
});

app.MapHub<DeckHub>("/hubs/deck");

app.Lifetime.ApplicationStarted.Register(() =>
{
    var telemetry = app.Services.GetRequiredService<SystemTelemetryService>();
    Console.WriteLine();
    Console.WriteLine("=== TabDeck Server Online ===");
    foreach (var url in telemetry.GetLanUrls())
    {
        Console.WriteLine($"  Tablet URL: {url}");
    }
    Console.WriteLine($"  Local URL : http://localhost:{port}");
    Console.WriteLine("=============================");
});

app.Run();
