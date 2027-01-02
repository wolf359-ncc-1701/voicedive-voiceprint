using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using VoiceDive.Core;

namespace VoiceDive.Platform.Windows;

/// <summary>Runs on the installing WPF dispatcher. Only Q/Space can be buffered.
/// All other key-down events become one anonymous typing pulse. No characters are decoded.</summary>
public sealed class ChordHook : IDisposable
{
    private const int WhKeyboardLl = 13, Q = 0x51, Space = 0x20, Injected = 0x10;
    private const int KeyDown = 0x100, SysKeyDown = 0x104, KeyUp = 0x101, SysKeyUp = 0x105;
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer timer;
    private readonly HookProc callback;
    private readonly Chord chord = new();
    private readonly List<ushort> pending = new(2);
    private nint handle, target;
    private bool qDown, spaceDown, disposed;
    public event Action? Triggered;
    public ChordHook()
    {
        callback = OnKey;
        timer = new DispatcherTimer(DispatcherPriority.Input, dispatcher);
        timer.Tick += Tick;
    }
    public void Install()
    {
        dispatcher.VerifyAccess();
        ObjectDisposedException.ThrowIf(disposed, this);
        if (handle != 0) return;
        handle = SetWindowsHookEx(WhKeyboardLl, callback, GetModuleHandle(null), 0);
        if (handle == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    private static bool Held(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;
    private nint OnKey(int code, nint message, nint pointer)
    {
        if (code < 0 || disposed || (Marshal.ReadInt32(pointer, 8) & Injected) != 0)
            return CallNextHookEx(0, code, message, pointer);
        var msg = (int)message;
        if (msg is not (KeyDown or SysKeyDown or KeyUp or SysKeyUp))
            return CallNextHookEx(0, code, message, pointer);
        bool press = msg is KeyDown or SysKeyDown;
        var key = Marshal.ReadInt32(pointer) switch { Q => Chord.Key.Q, Space => Chord.Key.Space, _ => Chord.Key.Other };
        if (key == Chord.Key.Other && !press) return CallNextHookEx(0, code, message, pointer);
        bool repeat = key == Chord.Key.Q ? qDown : key == Chord.Key.Space && spaceDown;
        if (key == Chord.Key.Q) qDown = press;
        if (key == Chord.Key.Space) spaceDown = press;
        bool plain = !Held(0x10) && !Held(0x11) && !Held(0x12) && !Held(0x5B) && !Held(0x5C);
        var now = AudioClock.Now;
        var verdict = press ? chord.Press(key, now, plain, repeat) : chord.Lift(key, now);
        Apply(verdict);
        if (verdict.Fate == Chord.Fate.Keep && key != Chord.Key.Other)
        {
            if (pending.Count == 0) target = GetForegroundWindow();
            if (pending.Count < 2) pending.Add((ushort)(key == Chord.Key.Q ? Q : Space));
        }
        Schedule();
        return verdict.Fate == Chord.Fate.Pass ? CallNextHookEx(0, code, message, pointer) : 1;
    }
    private void Apply(Chord.Verdict verdict)
    {
        if (verdict.Fire)
        {
            var unchanged = target != 0 && target == GetForegroundWindow();
            pending.Clear();
            if (unchanged) dispatcher.BeginInvoke(() => { if (!disposed) Triggered?.Invoke(); });
        }
        else if (verdict.Release) Release();
    }
    private void Release()
    {
        // Never replay a held key into a different window. Physical key-ups pass through.
        if (pending.Count > 0 && target != 0 && GetForegroundWindow() == target)
            NativeInput.ReplayHeldKeys(pending, target);
        pending.Clear();
    }
    private void Tick(object? sender, EventArgs e) { Apply(chord.Tick(AudioClock.Now)); Schedule(); }
    private void Schedule()
    {
        timer.Stop();
        if (chord.Due is not double due) return;
        timer.Interval = TimeSpan.FromSeconds(Math.Max(.001, due - AudioClock.Now));
        timer.Start();
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        timer.Stop();
        timer.Tick -= Tick;
        if (handle != 0) { UnhookWindowsHookEx(handle); handle = 0; }
        Release();
        GC.KeepAlive(callback);
    }
    private delegate nint HookProc(int code, nint message, nint pointer);
    [DllImport("user32.dll", SetLastError = true, EntryPoint = "SetWindowsHookExW")]
    private static extern nint SetWindowsHookEx(int id, HookProc proc, nint module, uint thread);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? module);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint ptr);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
}
