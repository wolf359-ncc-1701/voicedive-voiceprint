using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using VoiceDive.Core;

namespace VoiceDive.Platform.Windows;

// Any failure to identify the desktop, the owner process, or its token stops the operation.
internal static class WindowSecurity
{
    internal sealed record Identity(nint Handle, int Pid, long Creation, string ProcessName,
        string Title, ScreenRect Frame, int Integrity, int SelfIntegrity, bool Minimized);

    public static bool OnUserDesktop()
    {
        var desktop = OpenInputDesktop(0, false, 0x0001); // DESKTOP_READOBJECTS
        if (desktop == 0) return false;
        try
        {
            var name = new StringBuilder(128);
            return GetUserObjectInformation(desktop, 2, name, name.Capacity * 2, out _) &&
                   name.ToString().Equals("Default", StringComparison.OrdinalIgnoreCase);
        }
        finally { CloseDesktop(desktop); }
    }

    public static Identity? Inspect(nint hwnd, int? restrictedPid = null, bool allowMinimized = false)
    {
        if (hwnd == 0 || !IsWindowVisible(hwnd) || !IsWindowEnabled(hwnd)) return null;
        if (GetWindowThreadProcessId(hwnd, out int pid) == 0 || pid <= 0 ||
            (restrictedPid.HasValue && pid != restrictedPid)) return null;
        try
        {
            using var process = Process.GetProcessById(pid);
            using var self = Process.GetCurrentProcess();
            string name = process.ProcessName;
            if (Gate.IsHidden(name) || process.SessionId != self.SessionId) return null;
            int? current = Level(self.Id), target = Level(pid);
            if (current is null || target is null || target > current) return null;
            bool minimized = IsIconic(hwnd);
            if (minimized && !allowMinimized) return null;
            if (!GetWindowRect(hwnd, out var rect) || rect.Right <= rect.Left || rect.Bottom <= rect.Top)
                return null;
            var title = new StringBuilder(1025);
            _ = GetWindowText(hwnd, title, title.Capacity);
            if (Gate.IsHidden(name, title.ToString()) || !IsOwnedBy(hwnd, pid)) return null;
            return new Identity(hwnd, pid, process.StartTime.ToFileTimeUtc(), name, title.ToString(),
                new ScreenRect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top),
                target.Value, current.Value, minimized);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException
                                             or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return null; // The window may have gone away during enumeration.
        }
    }

    public static ScreenRect? ExtendedBounds(nint hwnd)
    {
        if (hwnd == 0) return null;
        if (DwmGetWindowAttribute(hwnd, 9, out RECT dwm, Marshal.SizeOf<RECT>()) == 0 &&
            dwm.Right > dwm.Left && dwm.Bottom > dwm.Top)
            return new ScreenRect(dwm.Left, dwm.Top, dwm.Right - dwm.Left, dwm.Bottom - dwm.Top);
        if (GetWindowRect(hwnd, out var rect) && rect.Right > rect.Left && rect.Bottom > rect.Top)
            return new ScreenRect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
        return null;
    }

    public static bool IsOwnedBy(nint hwnd, int pid) =>
        GetWindowThreadProcessId(hwnd, out var current) != 0 && current == pid;

    public static int? Level(int pid)
    {
        using var process = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (process.IsInvalid || !OpenProcessToken(process, 0x8, out var token)) return null;
        using (token)
        {
            const int tokenIntegrityLevel = 25;
            _ = GetTokenInformation(token, tokenIntegrityLevel, 0, 0, out var bytes);
            if (bytes < IntPtr.Size || bytes > 4096) return null;
            var buffer = Marshal.AllocHGlobal(bytes);
            try
            {
                if (!GetTokenInformation(token, tokenIntegrityLevel, buffer, bytes, out _)) return null;
                var sid = Marshal.ReadIntPtr(buffer);
                if (sid == 0 || !IsValidSid(sid)) return null;
                int parts = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
                if (parts == 0) return null;
                return Marshal.ReadInt32(GetSidSubAuthority(sid, parts - 1));
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }

    public static bool Activate(Identity target, int? restrictedPid)
    {
        if (!OnUserDesktop() || Inspect(target.Handle, restrictedPid, true) != target) return false;
        if (target.Minimized) ShowWindowAsync(target.Handle, 9);
        return SetForegroundWindow(target.Handle);
    }

    public static IReadOnlyList<Identity> ListWindows(Identity front, int? restrictedPid)
    {
        var result = new List<Identity> { front };
        EnumWindows((hwnd, _) =>
        {
            if (hwnd == front.Handle || GetWindow(hwnd, 4) != 0) return true;
            if (Inspect(hwnd, restrictedPid, true) is { Title.Length: > 0 } info) result.Add(info);
            return result.Count < 24;
        }, 0);
        return result;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }
    private delegate bool Enumerate(nint hwnd, nint context);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Enumerate callback, nint context);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out RECT rect, int size);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint hwnd, int show);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint hwnd, StringBuilder title, int max);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
    [DllImport("user32.dll")] private static extern nint OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(nint desktop);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetUserObjectInformation(nint handle, int index, StringBuilder data, int bytes, out int needed);
    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
    [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll")] private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int kind, nint data, int size, out int needed);
    [DllImport("advapi32.dll")] private static extern bool IsValidSid(nint sid);
    [DllImport("advapi32.dll")] private static extern nint GetSidSubAuthorityCount(nint sid);
    [DllImport("advapi32.dll")] private static extern nint GetSidSubAuthority(nint sid, int part);
}
