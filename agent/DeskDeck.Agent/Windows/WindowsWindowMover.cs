#if WINDOWS
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace DeskDeck.Agent;

/// <summary>
/// Windows by monitor on Windows: the monitors from EnumDisplayMonitors, the windows the taskbar would show (visible,
/// not cloaked on another virtual desktop, not tool windows), and moving one with SetWindowPos. A moved window is
/// maximized on the new monitor, so it fills it (not full screen: the taskbar stays).
/// </summary>
internal sealed class WindowsWindowMover : IWindowMover
{
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int Size; public RECT Monitor; public RECT Work; public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string String;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    private delegate bool MonitorProc(nint monitor, nint hdc, ref RECT rect, nint data);
    private delegate bool WindowProc(nint hwnd, nint data);

    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint hdc, nint clip, MonitorProc proc, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor, ref MONITORINFOEX info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevices(string? device, uint index, ref DISPLAY_DEVICE info, uint flags);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowProc proc, nint data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, uint cmd);
    [DllImport("user32.dll")] private static extern int GetWindowLong(nint hwnd, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint hwnd, StringBuilder text, int max);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hwnd, StringBuilder name, int max);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int cmd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint attach, uint to, bool on);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);

    private const uint GW_OWNER = 4, MONITOR_DEFAULTTONEAREST = 2, MONITORINFOF_PRIMARY = 1;
    private const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80, DWMWA_CLOAKED = 14, SW_RESTORE = 9, SW_MAXIMIZE = 3;
    private const uint SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;
    private static readonly HashSet<string> ShellClasses = new(StringComparer.Ordinal) { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd" };

    private sealed record Monitor(nint Handle, DeskDisplay Display, RECT Work);

    public DeskWindows List()
    {
        var monitors = Monitors();
        if (monitors.Count == 0) return new(false, "Windows listed no monitors", [], []);
        var windows = new List<DeskWindow>();
        foreach (var hwnd in TopWindows())
        {
            if (!GetWindowRect(hwnd, out var r)) continue;
            var handle = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            var monitor = monitors.FirstOrDefault(m => m.Handle == handle) ?? monitors[0];
            windows.Add(new(((long)hwnd).ToString(), AppName(hwnd), Title(hwnd), monitor.Display.Id,
                r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top));
        }
        return new(true, null, [.. monitors.Select(m => m.Display)], windows);
    }

    public string? Move(string window, string display)
    {
        if (!long.TryParse(window, out var id)) return "Unknown window";
        var hwnd = (nint)id;
        if (!IsWindowVisible(hwnd)) return "The window is gone";
        var monitors = Monitors();
        if (monitors.FirstOrDefault(m => m.Display.Id == display) is not { } to) return "That monitor is not connected";
        var handle = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        var from = monitors.FirstOrDefault(m => m.Handle == handle) ?? monitors[0];
        if (from.Display.Id == to.Display.Id) return null;
        if (IsZoomed(hwnd) || IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        if (!GetWindowRect(hwnd, out var r)) return "The window is gone";
        // placed within the work areas (the taskbar stays clear), as the window manager itself would
        var (x, y, w, h) = WindowMover.Place((r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), Work(from), Work(to));
        if (!SetWindowPos(hwnd, 0, x, y, w, h, SWP_NOZORDER | SWP_NOACTIVATE)) return "Windows would not let DeskDeck move this window";
        // it fills the new monitor (maximized, not full screen); restoring it later brings back the size placed above
        ShowWindow(hwnd, SW_MAXIMIZE);
        ToFront(hwnd);
        return null;
    }

    /// <summary>
    /// In front on its new monitor, not behind the windows already there. Windows lets a background program bring a
    /// window forward only while it shares input with the one in front, so DeskDeck joins that thread for the moment.
    /// </summary>
    private static void ToFront(nint hwnd)
    {
        if (SetForegroundWindow(hwnd)) return;
        var front = GetForegroundWindow();
        var frontThread = front == 0 ? 0 : GetWindowThreadProcessId(front, out _);
        var self = GetCurrentThreadId();
        var joined = frontThread != 0 && frontThread != self && AttachThreadInput(self, frontThread, true);
        try { BringWindowToTop(hwnd); SetForegroundWindow(hwnd); }
        finally { if (joined) AttachThreadInput(self, frontThread, false); }
    }


    private const string TabsMacOnly = "Browser tabs are only on macOS for now";
    public BrowserTabs AllTabs() => new(false, TabsMacOnly, []);
    public string? ActivateTab(string browser, string window, string tab) => TabsMacOnly;

    private static DeskDisplay Work(Monitor m) =>
        m.Display with { X = m.Work.Left, Y = m.Work.Top, W = m.Work.Right - m.Work.Left, H = m.Work.Bottom - m.Work.Top };

    private static List<Monitor> Monitors()
    {
        var list = new List<Monitor>();
        EnumDisplayMonitors(0, 0, (nint monitor, nint _, ref RECT _, nint _) =>
        {
            var info = new MONITORINFOEX { Size = Marshal.SizeOf<MONITORINFOEX>() };
            if (!GetMonitorInfo(monitor, ref info)) return true;
            var device = new DISPLAY_DEVICE { Size = Marshal.SizeOf<DISPLAY_DEVICE>() };
            var name = EnumDisplayDevices(info.Device, 0, ref device, 0) && device.String is { Length: > 0 } s ? s : info.Device.TrimStart('\\', '.');
            var m = info.Monitor;
            list.Add(new(monitor, new(info.Device, name, (info.Flags & MONITORINFOF_PRIMARY) != 0, m.Left, m.Top, m.Right - m.Left, m.Bottom - m.Top), info.Work));
            return true;
        }, 0);
        // two monitors of the same model get the same name: number them
        foreach (var group in list.GroupBy(m => m.Display.Name).Where(g => g.Count() > 1))
        {
            var n = 0;
            foreach (var m in group.OrderBy(m => m.Display.X)) list[list.IndexOf(m)] = m with { Display = m.Display with { Name = $"{m.Display.Name} {++n}" } };
        }
        // as they stand on the desk (Settings › System › Display): left to right, then top to bottom
        return [.. list.OrderBy(m => m.Display.X).ThenBy(m => m.Display.Y)];
    }

    /// <summary>The windows the taskbar shows, front to back.</summary>
    private static List<nint> TopWindows()
    {
        var list = new List<nint>();
        var self = (uint)Environment.ProcessId;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || GetWindow(hwnd, GW_OWNER) != 0) return true;
            if ((GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) != 0 || GetWindowTextLength(hwnd) == 0) return true;
            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 && cloaked != 0) return true; // another virtual desktop
            var cls = new StringBuilder(64); GetClassName(hwnd, cls, cls.Capacity);
            if (ShellClasses.Contains(cls.ToString())) return true;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == self) return true;
            list.Add(hwnd);
            return true;
        }, 0);
        return list;
    }

    private static string? Title(nint hwnd)
    {
        var text = new StringBuilder(GetWindowTextLength(hwnd) + 1);
        GetWindowText(hwnd, text, text.Capacity);
        return text.Length > 0 ? text.ToString() : null;
    }

    private static string AppName(nint hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var pid);
        try
        {
            using var p = Process.GetProcessById((int)pid);
            try { if (p.MainModule?.FileVersionInfo.FileDescription is { Length: > 0 } d) return d; } catch { /* another user's or elevated process */ }
            return p.ProcessName;
        }
        catch { return "App"; }
    }
}
#endif
