using System;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;

namespace Luma;

internal sealed record BrightnessReading(int Percent, string? Name, Func<Display, int, int?> Write);

internal static class Brightness
{
    public static BrightnessReading? Probe(Display display)
    {
        return WithPhysicalMonitors<BrightnessReading>(display.Handle, monitors =>
        {
            for (int index = 0; index < monitors.Length; index++)
            {
                var monitor = monitors[index];
                if (!GetMonitorBrightness(monitor.Handle, out uint min, out uint current, out uint max) || min >= max)
                    continue;

                int physicalIndex = index;
                return new BrightnessReading(Percent(min, current, max), monitor.Description,
                    (target, value) => WriteDdc(target, physicalIndex, min, max, value));
            }

            return null;
        }) ?? ProbeWmi(display.PnpInstance);
    }

    private static int? WriteDdc(Display display, int index, uint min, uint max, int percent)
    {
        return WithPhysicalMonitors<int?>(display.Handle, monitors =>
        {
            uint value = min + (uint)Math.Round((max - min) * (percent / 100.0));
            if (index >= monitors.Length || !SetMonitorBrightness(monitors[index].Handle, value))
                return null;
            return Percent(min, value, max);
        });
    }

    private static int Percent(uint min, uint value, uint max) =>
        (int)Math.Round((Math.Clamp(value, min, max) - min) * 100.0 / (max - min));

    private static T? WithPhysicalMonitors<T>(nint display, Func<PhysicalMonitor[], T?> action)
    {
        if (!GetNumberOfPhysicalMonitorsFromHMONITOR(display, out uint count) || count == 0)
            return default;

        var monitors = new PhysicalMonitor[count];
        if (!GetPhysicalMonitorsFromHMONITOR(display, count, monitors))
        {
            foreach (var monitor in monitors)
            {
                if (monitor.Handle != 0)
                    DestroyPhysicalMonitor(monitor.Handle);
            }
            return default;
        }

        try { return action(monitors); }
        finally { DestroyPhysicalMonitors(count, monitors); }
    }

    private static BrightnessReading? ProbeWmi(string? pnpInstance)
    {
        if (pnpInstance is null)
            return null;

        try
        {
            using var search = new ManagementObjectSearcher(@"root\wmi",
                "SELECT InstanceName, CurrentBrightness, Level FROM WmiMonitorBrightness WHERE Active = TRUE");
            using var rows = search.Get();
            foreach (ManagementObject row in rows)
            {
                using (row)
                {
                    if (row["InstanceName"] is not string instance ||
                        !(instance.Equals(pnpInstance, StringComparison.OrdinalIgnoreCase) ||
                          instance.StartsWith(pnpInstance + "_", StringComparison.OrdinalIgnoreCase)) ||
                        row["CurrentBrightness"] is not byte current)
                        continue;

                    var levels = row["Level"] as byte[] ?? Array.Empty<byte>();
                    return new BrightnessReading(Math.Min((int)current, 100), null,
                        (_, value) => WriteWmi(instance, levels, value));
                }
            }
        }
        catch (Exception ex) when (IsWmiError(ex)) { }

        return null;
    }

    private static int? WriteWmi(string instance, byte[] levels, int percent)
    {
        try
        {
            string escaped = instance.Replace(@"\", @"\\").Replace("\"", "\\\"");
            using var monitor = new ManagementObject(@"root\wmi",
                $"WmiMonitorBrightnessMethods.InstanceName=\"{escaped}\"", null);
            using var arguments = monitor.GetMethodParameters("WmiSetBrightness");
            arguments["Timeout"] = 0u;
            byte level = levels.Length == 0 ? (byte)percent : levels.MinBy(level => Math.Abs(level - percent));
            arguments["Brightness"] = level;
            using var result = monitor.InvokeMethod("WmiSetBrightness", arguments, null);
            return result?["ReturnValue"] is uint and 0u ? level : null;
        }
        catch (Exception ex) when (IsWmiError(ex)) { return null; }
    }

    private static bool IsWmiError(Exception error) =>
        error is ManagementException or COMException or InvalidOperationException or
            UnauthorizedAccessException or System.Security.SecurityException;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PhysicalMonitor
    {
        public nint Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
    }

    [DllImport("dxva2.dll")]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint monitor, out uint count);

    [DllImport("dxva2.dll")]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(nint monitor, uint count, [Out] PhysicalMonitor[] physical);

    [DllImport("dxva2.dll")]
    private static extern bool DestroyPhysicalMonitors(uint count, [In] PhysicalMonitor[] monitors);

    [DllImport("dxva2.dll")]
    private static extern bool DestroyPhysicalMonitor(nint monitor);

    [DllImport("dxva2.dll")]
    private static extern bool GetMonitorBrightness(nint monitor, out uint min, out uint current, out uint max);

    [DllImport("dxva2.dll")]
    private static extern bool SetMonitorBrightness(nint monitor, uint value);
}
