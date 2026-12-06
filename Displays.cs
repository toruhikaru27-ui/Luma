using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using Microsoft.Win32;

namespace Luma;

internal readonly record struct Display(
    nint Handle, string Id, string? PnpInstance, string Name, Native.Rect Bounds);

internal static class Displays
{
    public static List<Display> Enumerate()
    {
        var displays = new List<Display>();
        if (!Native.EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            if (Native.TryGetMonitor(monitor, out var info))
                displays.Add(Describe(monitor, info));
            return true;
        }, 0))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());

        return displays;
    }

    public static bool IsCurrent(Display display) =>
        Native.TryGetMonitor(display.Handle, out var info) &&
        GetId(info.Device, out _).Equals(display.Id, StringComparison.OrdinalIgnoreCase);

    private static Display Describe(nint monitor, Native.MonitorInfo info)
    {
        string id = GetId(info.Device, out var device);
        string[] parts = id.Split('#');
        string? pnp = parts.Length >= 4 ? $@"DISPLAY\{parts[1]}\{parts[2]}" : null;
        string name = ReadEdidName(pnp) ?? device.DeviceString ?? "";
        if (string.IsNullOrWhiteSpace(name) || name.StartsWith("Generic ", StringComparison.OrdinalIgnoreCase))
        {
            string displayNumber = info.Device.Replace(@"\\.\DISPLAY", "");
            name = $"Монитор {displayNumber}";
        }

        return new Display(monitor, id, pnp, name, info.Bounds);
    }

    private static string GetId(string adapter, out Native.DisplayDevice device)
    {
        var fallback = new Native.DisplayDevice();
        for (uint index = 0; ; index++)
        {
            device = new Native.DisplayDevice { Size = Marshal.SizeOf<Native.DisplayDevice>() };
            const uint getInterfaceName = 1;
            if (!Native.EnumDisplayDevicesW(adapter, index, ref device, getInterfaceName))
                break;

            if (string.IsNullOrWhiteSpace(device.DeviceId))
                continue;
            if ((device.Flags & 1) != 0)
                return device.DeviceId;
            if (string.IsNullOrEmpty(fallback.DeviceId))
                fallback = device;
        }

        device = fallback;
        return fallback.DeviceId ?? adapter;
    }

    private static string? ReadEdidName(string? instance)
    {
        if (instance is null)
            return null;

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{instance}\Device Parameters");
            if (key?.GetValue("EDID") is not byte[] { Length: >= 128 } edid)
                return null;

            for (int offset = 54; offset <= 108; offset += 18)
            {
                if (edid[offset] != 0 || edid[offset + 1] != 0 || edid[offset + 3] != 0xFC)
                    continue;

                string name = Encoding.ASCII.GetString(edid, offset + 5, 13).Trim('\0', '\n', '\r', ' ');
                if (name.Length != 0)
                    return name;
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or System.IO.IOException) { }

        return null;
    }
}

internal static partial class Native
{
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Rect
    {
        public readonly int Left;
        public readonly int Top;
        public readonly int Right;
        public readonly int Bottom;
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct MonitorInfo
    {
        public int Size;
        public Rect Bounds;
        public Rect WorkArea;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string Device;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string? DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string? DeviceString;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string? DeviceId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string? DeviceKey;
    }

    internal delegate bool MonitorCallback(nint monitor, nint hdc, nint rect, nint data);

    internal static bool TryGetMonitor(nint handle, out MonitorInfo info)
    {
        info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfoW(handle, ref info);
    }

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool EnumDisplayMonitors(nint hdc, nint clip, MonitorCallback callback, nint data);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern bool EnumDisplayDevicesW(string adapter, uint index, ref DisplayDevice device, uint flags);

    [DllImport("user32.dll")]
    internal static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    internal static extern nint MonitorFromPoint(Point point, uint flags);

    [DllImport("user32.dll")]
    internal static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool GetWindowRect(nint window, out Rect bounds);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    internal static readonly nint Topmost = -1;
    internal const uint NoSize = 0x0001, NoMove = 0x0002, NoZOrder = 0x0004,
        NoActivate = 0x0010, ShowWindow = 0x0040, NoOwnerZOrder = 0x0200;
}
