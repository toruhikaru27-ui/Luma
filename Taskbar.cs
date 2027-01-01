using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace Luma;

internal enum Edge { Top, Bottom, Left, Right }

internal static class Taskbar
{
    // The tray callback is dispatched for a click on the icon. The cursor may
    // already have moved by the time the UI thread handles that message.
    internal static nint ClickMonitor() => Native.MonitorFromPoint(MessagePoint(), 2);

    internal static Native.Point MessagePoint()
    {
        uint pos = GetMessagePos();
        var point = new Native.Point { X = (short)pos, Y = (short)(pos >> 16) };
        if (Native.MonitorFromPoint(point, 0) == 0 && Native.GetCursorPos(out var cursor))
            point = cursor;
        return point;
    }

    internal static Rectangle Rect(Native.Rect rect) =>
        Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);

    internal static Rectangle Find(nint monitor, Native.Rect bounds)
    {
        // A retracted taskbar may lie almost entirely on the next display.
        // Ask the shell which auto-hide window belongs to this screen first.
        const uint getAutoHideBarEx = 0x0B;
        for (uint side = 0; side < 4; side++)
        {
            var data = new AppBarData { Size = Marshal.SizeOf<AppBarData>(), Edge = side, Bounds = bounds };
            nint hidden = SHAppBarMessage(getAutoHideBarEx, ref data);
            if (hidden != 0 && Native.GetWindowRect(hidden, out var r) && r.Width > 0 && r.Height > 0)
                return Rect(r);
        }

        foreach (string name in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
        {
            nint bar = 0;
            while ((bar = FindWindowExW(0, bar, name, null)) != 0)
                if (MonitorFromWindow(bar, 2) == monitor && Native.GetWindowRect(bar, out var rect)
                    && rect.Width > 0 && rect.Height > 0)
                    return Rect(rect);
        }
        return Rectangle.Empty;
    }

    internal static Rectangle AvailableArea(Rectangle screen, Rectangle work, Rectangle bar, Edge edge)
    {
        // Use the full thickness even when only a thin reveal strip is visible.
        // Intersect with the work area so an existing inset is counted only once.
        if (bar.IsEmpty)
            return work;

        var reserved = edge switch
        {
            Edge.Top => Rectangle.FromLTRB(screen.Left, screen.Top + bar.Height, screen.Right, screen.Bottom),
            Edge.Bottom => Rectangle.FromLTRB(screen.Left, screen.Top, screen.Right, screen.Bottom - bar.Height),
            Edge.Left => Rectangle.FromLTRB(screen.Left + bar.Width, screen.Top, screen.Right, screen.Bottom),
            _ => Rectangle.FromLTRB(screen.Left, screen.Top, screen.Right - bar.Width, screen.Bottom)
        };
        var area = Rectangle.Intersect(work, reserved);
        return area.Width > 0 && area.Height > 0 ? area : work;
    }

    internal static Edge Detect(Rectangle screen, Rectangle work, Rectangle bar)
    {
        if (!bar.IsEmpty)
            return bar.Width >= bar.Height
                ? (Math.Abs(bar.Top - screen.Top) < Math.Abs(bar.Bottom - screen.Bottom) ? Edge.Top : Edge.Bottom)
                : (Math.Abs(bar.Left - screen.Left) < Math.Abs(bar.Right - screen.Right) ? Edge.Left : Edge.Right);

        // If Explorer cannot report the taskbar, use the largest reserved
        // strip. Ties and a completely unreserved desktop default to bottom.
        int bottom = screen.Bottom - work.Bottom;
        int top = work.Top - screen.Top;
        int left = work.Left - screen.Left;
        int right = screen.Right - work.Right;
        int largest = Math.Max(Math.Max(top, bottom), Math.Max(left, right));
        if (bottom == largest) return Edge.Bottom;
        if (top == largest) return Edge.Top;
        return left == largest ? Edge.Left : Edge.Right;
    }

    internal static (int X, int Y) Position(Rectangle area, Edge edge, int width, int height)
    {
        int gap = Math.Clamp(Math.Min(area.Width - width, area.Height - height) / 2, 0, 8);
        int left = area.Left + gap, top = area.Top + gap;
        int right = Math.Max(left, area.Right - width - gap);
        int bottom = Math.Max(top, area.Bottom - height - gap);
        return (edge == Edge.Left ? left : right, edge == Edge.Top ? top : bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public int Size;
        public nint Window;
        public uint Callback;
        public uint Edge;
        public Native.Rect Bounds;
        public nint Param;
    }

    [DllImport("shell32.dll")]
    private static extern nint SHAppBarMessage(uint message, ref AppBarData data);

    [DllImport("user32.dll")]
    private static extern uint GetMessagePos();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint FindWindowExW(nint parent, nint after, string name, string? title);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint window, uint flags);
}
