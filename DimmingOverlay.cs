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
    private Native.Rect bounds;

    public bool Apply(Native.Rect target, int percent)
    {
        if (percent == 0)
        {
            Dispose();
            return false;
        }

        const uint layered = 0x80000, transparent = 0x20, toolWindow = 0x80, noActivate = 0x08000000;
        const uint popup = 0x80000000, disabled = 0x08000000;
        bool created = window == 0;
        if (created)
        {
            if (!EnsureClass())
                return false;
            window = CreateWindowExW(layered | transparent | toolWindow | noActivate, ClassName, "",
                popup | disabled, target.Left, target.Top, target.Width, target.Height, 0, 0, Module, 0);
            if (window == 0)
                return false;
        }

        const uint useAlpha = 2;
        if (!SetLayeredWindowAttributes(window, 0, (byte)Math.Round(percent * 255 / 100.0), useAlpha))
        {
            Dispose();
            return false;
        }

        if (created || target != bounds)
        {
            uint flags = Native.NoActivate | Native.ShowWindow;
            if (!created)
                flags |= Native.NoZOrder;
            if (!Native.SetWindowPos(window, Native.Topmost, target.Left, target.Top, target.Width, target.Height, flags))
            {
                Dispose();
                return false;
            }
            bounds = target;
        }

        return created;
    }

    public void Dispose()
    {
        if (window == 0)
            return;

        DestroyWindow(window);
        window = 0;
    }

    public static void Unregister()
    {
        if (registered && UnregisterClassW(ClassName, Module))
            registered = false;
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

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern ushort RegisterClassW(ref WindowClass windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool UnregisterClassW(string name, nint instance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint DefWindowProcW(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(nint window, uint colorKey, byte alpha, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint window);

    [DllImport("gdi32.dll")]
    private static extern nint GetStockObject(int type);
}
