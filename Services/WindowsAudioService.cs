using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using TabDeck.Models;

namespace TabDeck.Services;

/// <summary>
/// Controls Windows master audio endpoint volume, mute state, and media transport keys.
/// </summary>
public sealed class WindowsAudioService : IDisposable
{
    private const byte VkVolumeMute = 0xAD;
    private const byte VkVolumeDown = 0xAE;
    private const byte VkVolumeUp = 0xAF;
    private const byte VkMediaNext = 0xB0;
    private const byte VkMediaPrev = 0xB1;
    private const byte VkMediaStop = 0xB2;
    private const byte VkMediaPlayPause = 0xB3;
    private const uint KeyEventFKeyUp = 0x0002;

    private readonly MMDeviceEnumerator _enumerator = new();
    private readonly object _lock = new();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    public AudioState GetState()
    {
        lock (_lock)
        {
            try
            {
                using var device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                var vol = (int)Math.Round(device.AudioEndpointVolume.MasterVolumeLevelScalar * 100f);
                var muted = device.AudioEndpointVolume.Mute;
                return new AudioState { Volume = Math.Clamp(vol, 0, 100), IsMuted = muted };
            }
            catch
            {
                return new AudioState { Volume = 0, IsMuted = false };
            }
        }
    }

    public AudioState SetVolume(int level)
    {
        var clamped = Math.Clamp(level, 0, 100);
        lock (_lock)
        {
            try
            {
                using var device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                device.AudioEndpointVolume.MasterVolumeLevelScalar = clamped / 100f;
                if (clamped > 0 && device.AudioEndpointVolume.Mute)
                {
                    device.AudioEndpointVolume.Mute = false;
                }
            }
            catch
            {
                // Ignore if no active audio output device is present
            }
        }

        return GetState();
    }

    public AudioState SetMute(bool? muted)
    {
        lock (_lock)
        {
            try
            {
                using var device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                var nextState = muted ?? !device.AudioEndpointVolume.Mute;
                device.AudioEndpointVolume.Mute = nextState;
            }
            catch
            {
                // Ignore if no active audio output device is present
            }
        }

        return GetState();
    }

    public AudioState StepVolume(int deltaPercent)
    {
        var current = GetState();
        return SetVolume(current.Volume + deltaPercent);
    }

    public AudioState SendMediaCommand(string command)
    {
        switch (command.Trim().ToLowerInvariant())
        {
            case "playpause":
            case "play":
            case "pause":
                TapVirtualKey(VkMediaPlayPause);
                break;
            case "next":
                TapVirtualKey(VkMediaNext);
                break;
            case "prev":
            case "previous":
                TapVirtualKey(VkMediaPrev);
                break;
            case "stop":
                TapVirtualKey(VkMediaStop);
                break;
            case "mute":
                return SetMute(null);
            case "volup":
                return StepVolume(5);
            case "voldown":
                return StepVolume(-5);
            case "hw_mute":
                TapVirtualKey(VkVolumeMute);
                break;
            case "hw_volup":
                TapVirtualKey(VkVolumeUp);
                break;
            case "hw_voldown":
                TapVirtualKey(VkVolumeDown);
                break;
            default:
                throw new ArgumentException($"Comando de mídia desconhecido: {command}");
        }

        return GetState();
    }

    private static void TapVirtualKey(byte vk)
    {
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, KeyEventFKeyUp, UIntPtr.Zero);
    }

    public void Dispose()
    {
        _enumerator.Dispose();
    }
}
