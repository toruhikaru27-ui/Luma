using System;
using System.Runtime.InteropServices;

namespace Luma;

internal sealed class DimmingOverlay : IDisposable
{
    private const string ClassName = "Luma.DimmingOverlay";
    private static readonly nint Module = GetModuleHandleW(null);
    private static readonly WindowProc Procedure = DefWindowProcW;
    private static bool registered;
    private nint window;
    private nint lastObstruction;
    private long nextPromotion;
    private long lastBlocked;
    private int repeatedPromotions;
    private int alphaFailures;
    private int positionFailures;

    public bool Apply(Native.Rect target, int percent, bool reapplyAlpha = false)
    {
        if (percent == 0)
        {
            Dispose();
            return false;
        }

        const uint layered = 0x80000, transparent = 0x20, toolWindow = 0x80, noActivate = 0x08000000;
        const uint requiredStyles = layered | transparent | toolWindow | noActivate;
        const uint popup = 0x80000000, disabled = 0x08000000;
        if (window != 0 && !Native.IsWindow(window))
            window = 0;
        bool created = window == 0;
        if (created)
        {
            if (!EnsureClass())
                return false;
            window = CreateWindowExW(requiredStyles, ClassName, "",
                popup | disabled, target.Left, target.Top, target.Width, target.Height, 0, 0, Module, 0);
            if (window == 0)
            {
                Diagnostics.LastError(nameof(CreateWindowExW));
                return false;
            }
            lastObstruction = 0;
            nextPromotion = 0;
            repeatedPromotions = 0;
            alphaFailures = positionFailures = 0;
        }

        uint styles = Native.ExtendedStyles(window);
        if ((styles & requiredStyles) != requiredStyles)
        {
            Diagnostics.Message("Overlay styles changed; recreating the click-through window.");
            Dispose();
            return false;
        }

        const uint useAlpha = 2;
        byte desiredAlpha = (byte)Math.Round(Math.Clamp(percent, 0, 95) * 255 / 100.0);
        bool updateAlpha = created || reapplyAlpha;
        if (!updateAlpha)
        {
            if (!GetLayeredWindowAttributes(window, out _, out byte alpha, out uint mode))
            {
                Diagnostics.LastError(nameof(GetLayeredWindowAttributes));
                updateAlpha = true;
            }
            else
                updateAlpha = alpha != desiredAlpha || mode != useAlpha;
        }

        if (updateAlpha && !SetLayeredWindowAttributes(window, 0, desiredAlpha, useAlpha))
        {
            Diagnostics.LastError(nameof(SetLayeredWindowAttributes));
            if (created || ++alphaFailures >= 2)
                Dispose();
            return false;
        }
        alphaFailures = 0;

        bool hidden = !Native.IsWindowVisible(window);
        bool foundBounds = Native.GetWindowRect(window, out var actual);
        if (!foundBounds)
            Diagnostics.LastError(nameof(Native.GetWindowRect));
        bool moved = !foundBounds || actual != target;
        bool missingTopmost = (styles & Native.TopmostStyle) == 0;
        nint obstruction = !hidden && !missingTopmost ? Native.FindObstruction(window, target) : 0;
        bool promote = hidden || missingTopmost || ShouldPromote(obstruction);
        if (!hidden && !moved && !promote)
            return false;

        uint flags = Native.NoActivate | Native.NoOwnerZOrder;
        flags |= hidden ? Native.ShowWindow : 0;
        flags |= moved ? 0 : Native.NoMove | Native.NoSize;
        flags |= promote ? 0 : Native.NoZOrder;
        if (!Native.SetWindowPos(window, promote ? Native.Topmost : 0, target.Left, target.Top,
                target.Width, target.Height, flags))
        {
            Diagnostics.LastError(nameof(Native.SetWindowPos));
            if (created || ++positionFailures >= 2)
                Dispose();
            return false;
        }
        positionFailures = 0;

        return promote || hidden;
    }

    private bool ShouldPromote(nint obstruction)
    {
        long now = Environment.TickCount64;
        if (obstruction == 0)
        {
            if (now - lastBlocked >= 4000)
            {
                lastObstruction = 0;
                repeatedPromotions = 0;
            }
            return false;
        }

        if (now < nextPromotion)
            return false;

        if (obstruction != lastObstruction)
            repeatedPromotions = 0;
        lastBlocked = now;
        if (repeatedPromotions >= 4)
            return false;

        lastObstruction = obstruction;
        nextPromotion = now + (800L << repeatedPromotions);
        repeatedPromotions++;
        return true;
    }

    public void Dispose()
    {
        if (window == 0)
            return;

        if (!Native.IsWindow(window) || DestroyWindow(window))
            window = 0;
        else
            Diagnostics.LastError(nameof(DestroyWindow));
    }

    public static void Unregister()
    {
        if (!registered)
            return;
        if (UnregisterClassW(ClassName, Module))
            registered = false;
        else
            Diagnostics.LastError(nameof(UnregisterClassW));
    }

    private static bool EnsureClass()
    {
        if (!registered)
        {
            const int blackBrush = 4;
            var windowClass = new WindowClass
            {
                Procedure = Procedure,
                Instance = Module,
                Background = GetStockObject(blackBrush),
                ClassName = ClassName
            };
            registered = RegisterClassW(ref windowClass) != 0;
            if (!registered)
                Diagnostics.LastError(nameof(RegisterClassW));
        }

        return registered;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint WindowProc(nint window, uint message, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Style;
        public WindowProc Procedure;
        public int ClassExtra;
        public int WindowExtra;
        public nint Instance;
        public nint Icon;
        public nint Cursor;
        public nint Background;
        public string? Menu;
        public string ClassName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint GetModuleHandleW(string? name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern ushort RegisterClassW(ref WindowClass windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool UnregisterClassW(string name, nint instance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint DefWindowProcW(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(nint window, uint colorKey, byte alpha, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetLayeredWindowAttributes(nint window, out uint key, out byte alpha, out uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(nint window);

    [DllImport("gdi32.dll")]
    private static extern nint GetStockObject(int type);
}
