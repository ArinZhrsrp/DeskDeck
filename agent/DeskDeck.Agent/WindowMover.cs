namespace DeskDeck.Agent;

/// <summary>A monitor, in the desktop's global coordinates (top-left origin, as macOS and Windows both report windows).</summary>
public sealed record DeskDisplay(string Id, string Name, bool Main, int X, int Y, int W, int H);

/// <summary>An app window on one of the monitors.</summary>
public sealed record DeskWindow(string Id, string App, string? Title, string Display, int X, int Y, int W, int H);

public sealed record DeskWindows(bool Available, string? Error, IReadOnlyList<DeskDisplay> Displays, IReadOnlyList<DeskWindow> Windows);

public sealed record BrowserTab(string Id, string Title, string Url, bool Active);

/// <summary>A browser window and its tabs. <see cref="Display"/>: the monitor it is on (null when it is off every monitor).</summary>
public sealed record BrowserWindow(string Id, string Browser, string? Display, string? DisplayName, bool Minimized, IReadOnlyList<BrowserTab> Tabs);

public sealed record BrowserTabs(bool Available, string? Error, IReadOnlyList<BrowserWindow> Windows);

/// <summary>
/// Windows by monitor: list the open windows on each monitor and move one to another monitor.
/// macOS reads windows through CoreGraphics and moves them through Accessibility; Windows uses the window manager itself.
/// </summary>
internal interface IWindowMover
{
    DeskWindows List();
    /// <summary>Null when done, otherwise what went wrong.</summary>
    string? Move(string window, string display);
    /// <summary>The tabs of the running browsers' windows (Browser tabs widget).</summary>
    BrowserTabs AllTabs();
    /// <summary>Shows one tab on the computer. Null when done, otherwise what went wrong.</summary>
    string? ActivateTab(string browser, string window, string tab);
}

internal static class WindowMover
{
    public static IWindowMover? Create()
    {
#if WINDOWS
        return new WindowsWindowMover();
#else
        return OperatingSystem.IsMacOS() ? new MacWindowMover() : null;
#endif
    }

    /// <summary>
    /// Where a window lands on another monitor: at the same distance from that monitor's top-left corner as it had on its
    /// own, pulled in so it stays whole on the new monitor, and made smaller only when it is bigger than that monitor.
    /// <paramref name="top"/> is space the system keeps at the top of the target (the macOS menu bar).
    /// </summary>
    internal static (int X, int Y, int W, int H) Place((int X, int Y, int W, int H) window, DeskDisplay from, DeskDisplay to, int top = 0)
    {
        var w = Math.Min(window.W, to.W);
        var h = Math.Min(window.H, to.H - top);
        var x = to.X + Math.Clamp(window.X - from.X, 0, Math.Max(0, to.W - w));
        var y = to.Y + top + Math.Clamp(window.Y - from.Y - top, 0, Math.Max(0, to.H - top - h));
        return (x, y, w, h);
    }

    /// <summary>The monitor holding most of a window: the one its centre is on, else the nearest one.</summary>
    internal static DeskDisplay? DisplayOf(IReadOnlyList<DeskDisplay> displays, int x, int y, int w, int h)
    {
        if (displays.Count == 0) return null;
        double cx = x + w / 2.0, cy = y + h / 2.0;
        foreach (var d in displays)
            if (cx >= d.X && cx < d.X + d.W && cy >= d.Y && cy < d.Y + d.H) return d;
        return displays.MinBy(d =>
        {
            var dx = Math.Max(Math.Max(d.X - cx, 0), cx - (d.X + d.W));
            var dy = Math.Max(Math.Max(d.Y - cy, 0), cy - (d.Y + d.H));
            return dx * dx + dy * dy;
        });
    }
}
