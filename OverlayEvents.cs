using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Luma;

internal sealed class OverlayEvents : IDisposable
{
    private readonly Action changed;
    private readonly Native.WinEventCallback callback;
    private readonly List<nint> hooks = new(3);

    public OverlayEvents(Action changed)
    {
        this.changed = changed;
        callback = OnEvent;
        Hook(0x0003, 0x0003); // EVENT_SYSTEM_FOREGROUND
        Hook(0x000B, 0x000B); // EVENT_SYSTEM_MOVESIZEEND
        Hook(0x8002, 0x8004); // EVENT_OBJECT_SHOW, HIDE, REORDER
    }

    private void Hook(uint first, uint last)
    {
        const uint skipOwnProcess = 0x0002; // WINEVENT_OUTOFCONTEXT is zero.
        nint hook = Native.SetWinEventHook(first, last, 0, callback, 0, 0, skipOwnProcess);
        if (hook == 0)
            Diagnostics.LastError(nameof(Native.SetWinEventHook));
        else
            hooks.Add(hook);
    }

    private void OnEvent(nint hook, uint type, nint window, int objectId, int childId, uint thread, uint time)
    {
        if (window != 0 && objectId == 0 && childId == 0 && Native.IsTopLevel(window))
            changed();
    }

    public void Dispose()
    {
        foreach (nint hook in hooks)
            if (!Native.UnhookWinEvent(hook))
                Diagnostics.LastError(nameof(Native.UnhookWinEvent));
        hooks.Clear();
        GC.KeepAlive(callback);
    }
}

internal static partial class Native
{
    internal const uint TopmostStyle = 0x00000008;

    internal static uint ExtendedStyles(nint window)
    {
        int styles = GetWindowLongW(window, -20); // GWL_EXSTYLE
        if (styles == 0 && Marshal.GetLastPInvokeError() != 0)
            Diagnostics.LastError(nameof(GetWindowLongW));
        return (uint)styles;
    }

    internal static bool IsTopLevel(nint window) => GetAncestor(window, 2) == window; // GA_ROOT

    internal static nint FindObstruction(nint overlay, Rect target)
    {
        const uint previousWindow = 3; // GW_HWNDPREV moves up the Z-order.
        nint candidate = overlay;
        // Bound traversal because top-level windows can disappear while Z-order is being queried.
        for (int i = 0; i < 256; i++)
        {
            candidate = GetWindow(candidate, previousWindow);
            if (candidate == 0)
                break;
            if (!IsWindowVisible(candidate) || IsIconic(candidate) ||
                GetWindowThreadProcessId(candidate, out uint process) == 0 || process == (uint)Environment.ProcessId)
                continue;
            if (DwmGetWindowAttribute(candidate, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                continue;
            if (GetWindowRect(candidate, out Rect area) && area.Left < target.Right && area.Right > target.Left &&
                    area.Top < target.Bottom && area.Bottom > target.Top)
                return candidate;
        }
        return 0;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    internal delegate void WinEventCallback(nint hook, uint type, nint window, int objectId, int childId, uint thread, uint time);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern nint SetWinEventHook(uint first, uint last, nint module, WinEventCallback callback,
        uint process, uint thread, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool UnhookWinEvent(nint hook);

    [DllImport("user32.dll")]
    internal static extern bool IsWindow(nint window);

    [DllImport("user32.dll")]
    internal static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint window, uint command);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern int GetWindowLongW(nint window, int index);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, uint attribute, out int value, uint size);
}
