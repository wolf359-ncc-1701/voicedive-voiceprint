using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32;
using VoiceDive.Core;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("VoiceDive.Platform.Windows.Tests")]

namespace VoiceDive.Platform.Windows;

/// <summary>Used only after UI Automation has verified the target and local Gate has approved the action.</summary>
internal static class NativeInput
{
    private const uint Up = 2, UnicodeKey = 4, Extended = 1;
    private const nuint Tag = 0x564456;
    private static readonly Dictionary<string, ushort> VirtualKeys = new()
    {
        ["return"] = 0x0D, ["escape"] = 0x1B, ["tab"] = 9, ["space"] = 0x20, ["delete"] = 0x2E,
        ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28, ["home"] = 0x24,
        ["end"] = 0x23, ["pagedown"] = 0x22, ["pageup"] = 0x21, ["backspace"] = 8,
        ["="] = 0xBB, ["-"] = 0xBD, ["["] = 0xDB, ["]"] = 0xDD, ["/"] = 0xBF,
        ["ctrl"] = 0x11, ["alt"] = 0x12, ["shift"] = 0x10, ["win"] = 0x5B
    };

    private static bool Unmodified() => new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C, 1, 2, 4 }
        .All(k => (GetAsyncKeyState(k) & 0x8000) == 0);

    // The hook buffers only the user's physical Q/Space key-downs. Reuse the platform-sized
    // INPUT union here so an AnyCPU build has the correct alignment on both x86 and x64.
    internal static void ReplayHeldKeys(IReadOnlyList<ushort> keys, nint target)
    {
        if (keys.Count is < 1 or > 2 || target == 0 || keys.Any(k => k is not (0x51 or 0x20))) return;
        var events = keys.Select(k => Key(k, 0, 0)).ToArray();
        if (WindowSecurity.GetForegroundWindow() == target)
            _ = SendInput((uint)events.Length, events, Marshal.SizeOf<Input>());
    }

    private static ushort KeyCode(string key)
    {
        if (VirtualKeys.TryGetValue(key, out ushort value)) return value;
        if (key.Length == 1 && char.IsAsciiLetterOrDigit(key[0])) return char.ToUpperInvariant(key[0]);
        if (key.Length is 2 or 3 && key[0] == 'f' && key[1] is >= '1' and <= '9' &&
            int.TryParse(key.AsSpan(1), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out int n) && n is > 0 and <= 12)
            return (ushort)(0x6F + n);
        return 0;
    }

    public static bool Keys(KeyCombo combo, Func<bool> valid)
    {
        if (combo.Mods.Any(m => m is not ("ctrl" or "alt" or "shift" or "win")) ||
            combo.Mods.Contains("win") && combo.Key is not ("down" or "tab" or "s") ||
            combo.Key is "ctrl" or "shift" or "alt" || combo.Key == "win" && combo.Mods.Count != 0 ||
            combo.Key == "delete" && combo.Mods.Contains("ctrl") && combo.Mods.Contains("alt")) return false;
        var keys = combo.Mods.Select(KeyCode).Append(KeyCode(combo.Key)).ToArray();
        return keys.All(k => k != 0) && Chord(keys, valid);
    }

    private static bool Chord(ushort[] keys, Func<bool> valid)
    {
        uint Flags(ushort code) => code is >= 0x21 and <= 0x28 or 0x2E or 0x5B or 0xAE or 0xAF ? Extended : 0;
        var events = keys.Select(k => Key(k, 0, Flags(k)))
            .Concat(keys.Reverse().Select(k => Key(k, 0, Flags(k) | Up))).ToArray();
        if (!valid() || !Unmodified()) return false;
        var sent = SendInput((uint)events.Length, events, Marshal.SizeOf<Input>());
        if (sent == events.Length) return true;
        // A partial batch must never leave an injected modifier held down.
        if (sent > 0)
        {
            var held = Math.Min((int)sent, events.Length - (int)sent);
            var releases = events[^held..];
            _ = SendInput((uint)releases.Length, releases, Marshal.SizeOf<Input>());
        }
        return false;
    }

    public static bool Unicode(string text, Func<bool> valid) => Unicode(text, valid, batch =>
    {
        var events = Array.ConvertAll(batch, part => Key(0, part.Scan, part.Flags));
        return Unmodified() && SendInput((uint)events.Length, events, Marshal.SizeOf<Input>()) == events.Length;
    });

    // Separate packing from dispatch so tests can exercise cancellation and UTF-16 without a global key event.
    internal static bool Unicode(string text, Func<bool> valid, Func<(ushort Scan, uint Flags)[], bool> emit)
    {
        // A literal CR/LF or tab may submit a form or move focus within a native batch.
        // Multiline text must use the bound ValuePattern, never global keyboard emulation.
        if (string.IsNullOrEmpty(text) || text.Any(char.IsControl)) return false;
        for (int i = 0; i < text.Length; i++)
        {
            if (!char.IsSurrogate(text[i])) continue;
            if (!char.IsSurrogatePair(text, i)) return false;
            i++;
        }
        for (int start = 0; start < text.Length;)
        {
            int end = Math.Min(start + 32, text.Length);
            if (end < text.Length && char.IsHighSurrogate(text[end - 1])) end--;
            if (end <= start) return false;
            var events = new (ushort Scan, uint Flags)[(end - start) * 2];
            for (int i = start; i < end; i++)
            {
                events[2 * (i - start)] = (text[i], UnicodeKey);
                events[2 * (i - start) + 1] = (text[i], UnicodeKey | Up);
            }
            if (!valid() || !emit(events)) return false;
            start = end;
        }
        return true;
    }

    public static bool MouseClick(Point point, Func<bool> valid)
    {
        int left = GetSystemMetrics(76), top = GetSystemMetrics(77);
        int width = GetSystemMetrics(78), height = GetSystemMetrics(79);
        if (width <= 1 || height <= 1 || !double.IsFinite(point.X + point.Y) ||
            point.X < left || point.Y < top || point.X >= left + width || point.Y >= top + height) return false;
        var move = Mouse(0x8000 | 0x4000 | 1);
        move.Data.Mouse.X = (int)Math.Round((point.X - left) * 65535 / (width - 1));
        move.Data.Mouse.Y = (int)Math.Round((point.Y - top) * 65535 / (height - 1));
        Input[] events = [move, Mouse(2), Mouse(4)];
        return valid() && Unmodified() && SendInput(3, events, Marshal.SizeOf<Input>()) == 3;
    }

    public static bool Volume(int amount, Func<bool> valid)
    {
        if (amount == 0) return false;
        ushort code = amount > 0 ? (ushort)0xAF : (ushort)0xAE;
        int steps = (int)((Math.Clamp(Math.Abs((long)amount), 1, 100) + 1) / 2);
        for (int i = 0; i < steps; i++) if (!Chord([code], valid)) return false;
        return true;
    }

    public static bool Theme(bool dark, Func<bool> valid)
    {
        if (!valid()) return false;
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", true);
        if (key == null || !valid()) return false;
        foreach (string setting in new[] { "AppsUseLightTheme", "SystemUsesLightTheme" })
            key.SetValue(setting, dark ? 0 : 1, RegistryValueKind.DWord);
        _ = SendMessageTimeout(0xFFFF, 0x001A, 0, "ImmersiveColorSet", 2, 100, out _);
        return true;
    }

    private static Input Key(ushort key, ushort scan, uint flags) => new()
    {
        Type = 1,
        Data = new InputUnion { Keyboard = new Keyboard { Code = key, Scan = scan, Flags = flags, ExtraInfo = Tag } }
    };

    private static Input Mouse(uint flags) => new()
    {
        Type = 0,
        Data = new InputUnion { Mouse = new MouseEvent { Flags = flags, ExtraInfo = Tag } }
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct Input { public uint Type; public InputUnion Data; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseEvent Mouse;
        [FieldOffset(0)] public Keyboard Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Keyboard { public ushort Code, Scan; public uint Flags, Time; public nuint ExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseEvent { public int X, Y; public uint Data, Flags, Time; public nuint ExtraInfo; }

    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] input, int size);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeout(nint hwnd, uint message, nuint wParam, string lParam,
        uint flags, uint timeout, out nuint result);
}
