using System.Runtime.InteropServices;

namespace TabDeck.Services;

/// <summary>
/// Sends Windows keyboard shortcuts and Unicode text macros via user32 SendInput.
/// </summary>
public sealed class KeyboardMacroService
{
    private const uint InputKeyboard = 1;
    private const uint KeyEventFKeyUp = 0x0002;
    private const uint KeyEventFUnicode = 0x0004;

    private static readonly Dictionary<string, ushort> KeyMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["CTRL"] = 0x11,
        ["CONTROL"] = 0x11,
        ["ALT"] = 0x12,
        ["SHIFT"] = 0x10,
        ["WIN"] = 0x5B,
        ["LWIN"] = 0x5B,
        ["ENTER"] = 0x0D,
        ["RETURN"] = 0x0D,
        ["ESC"] = 0x1B,
        ["ESCAPE"] = 0x1B,
        ["TAB"] = 0x09,
        ["SPACE"] = 0x20,
        ["BACKSPACE"] = 0x08,
        ["DELETE"] = 0x2E,
        ["DEL"] = 0x2E,
        ["HOME"] = 0x24,
        ["END"] = 0x23,
        ["PGUP"] = 0x21,
        ["PGDN"] = 0x22,
        ["LEFT"] = 0x25,
        ["UP"] = 0x26,
        ["RIGHT"] = 0x27,
        ["DOWN"] = 0x28,
        ["PRINTSCREEN"] = 0x2C,
        ["PRTSC"] = 0x2C,
        ["PAUSE"] = 0x13,
        ["CAPSLOCK"] = 0x14,
        ["F1"] = 0x70, ["F2"] = 0x71, ["F3"] = 0x72, ["F4"] = 0x73,
        ["F5"] = 0x74, ["F6"] = 0x75, ["F7"] = 0x76, ["F8"] = 0x77,
        ["F9"] = 0x78, ["F10"] = 0x79, ["F11"] = 0x7A, ["F12"] = 0x7B,
        ["OEM_3"] = 0xC0, ["`"] = 0xC0,
        ["["] = 0xDB, ["]"] = 0xDD,
        ["-"] = 0xBD, ["="] = 0xBB,
        [","] = 0xBC, ["."] = 0xBE, ["/"] = 0xBF, [";"] = 0xBA
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct InputPacket
    {
        public uint Type;
        public InputUnion Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseData Mouse;
        [FieldOffset(0)] public KeyboardData Keyboard;
        [FieldOffset(0)] public HardwareData Hardware;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseData
    {
        public int Dx;
        public int Dy;
        public uint MouseDataValue;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardData
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HardwareData
    {
        public uint Message;
        public ushort ParamL;
        public ushort ParamH;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, InputPacket[] pInputs, int cbSize);

    public void SendHotkey(string shortcut)
    {
        if (string.IsNullOrWhiteSpace(shortcut))
        {
            throw new ArgumentException("Atalho vazio.");
        }

        // Support comma-separated macro steps, e.g. "CTRL+C, CTRL+V"
        var steps = shortcut.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var step in steps)
        {
            SendSingleChord(step);
            if (steps.Length > 1)
            {
                Thread.Sleep(60);
            }
        }
    }

    public void TypeText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var inputs = new List<InputPacket>(text.Length * 2);
        foreach (var ch in text)
        {
            if (ch == '\r')
            {
                continue;
            }

            if (ch == '\n')
            {
                inputs.Add(KeyPacket(0x0D, 0, 0));
                inputs.Add(KeyPacket(0x0D, 0, KeyEventFKeyUp));
                continue;
            }

            inputs.Add(KeyPacket(0, ch, KeyEventFUnicode));
            inputs.Add(KeyPacket(0, ch, KeyEventFUnicode | KeyEventFKeyUp));
        }

        Dispatch(inputs);
    }

    private static void SendSingleChord(string chord)
    {
        var tokens = chord.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var keys = new List<ushort>(tokens.Length);

        foreach (var token in tokens)
        {
            keys.Add(ResolveVirtualKey(token));
        }

        var packets = new List<InputPacket>(keys.Count * 2);
        foreach (var vk in keys)
        {
            packets.Add(KeyPacket(vk, 0, 0));
        }

        for (var i = keys.Count - 1; i >= 0; i--)
        {
            packets.Add(KeyPacket(keys[i], 0, KeyEventFKeyUp));
        }

        Dispatch(packets);
    }

    private static ushort ResolveVirtualKey(string token)
    {
        if (KeyMap.TryGetValue(token, out var mapped))
        {
            return mapped;
        }

        if (token.Length == 1)
        {
            var ch = char.ToUpperInvariant(token[0]);
            if (ch is (>= 'A' and <= 'Z') or (>= '0' and <= '9'))
            {
                return ch;
            }
        }

        throw new ArgumentException($"Tecla não suportada: {token}");
    }

    private static InputPacket KeyPacket(ushort vk, ushort scan, uint flags) => new()
    {
        Type = InputKeyboard,
        Data = new InputUnion
        {
            Keyboard = new KeyboardData
            {
                VirtualKey = vk,
                ScanCode = scan,
                Flags = flags
            }
        }
    };

    private static void Dispatch(List<InputPacket> packets)
    {
        if (packets.Count == 0)
        {
            return;
        }

        var array = packets.ToArray();
        SendInput((uint)array.Length, array, Marshal.SizeOf<InputPacket>());
    }
}
