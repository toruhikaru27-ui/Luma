using System;
using System.Runtime.InteropServices;

namespace Luma;

// Keep the display DC tied to the output whose calibration we captured.
internal sealed class OutputDimming
{
    private nint dc;
    private string? output;
    private readonly ushort[] baseline = new ushort[768];
    private readonly ushort[] desired = new ushort[768];
    private readonly ushort[] candidate = new ushort[768];
    private readonly ushort[] current = new ushort[768];
    private int applied = -1;
    private int rejected = -1;
    private long nextRead;

    public bool Apply(string device, int percent, bool refresh)
    {
        if (output != device)
        {
            Reset();
            output = device;
        }
        if (refresh)
            rejected = -1;
        if (rejected == percent)
            return false;

        if (dc == 0)
        {
            dc = CreateDCW("DISPLAY", device, null, 0);
            if (dc == 0 || !GetDeviceGammaRamp(dc, baseline))
                return Reject(percent);
        }

        if (applied >= 0)
        {
            if (applied == percent && !refresh && Environment.TickCount64 < nextRead)
                return true;
            if (!GetDeviceGammaRamp(dc, current))
                return Reject(percent);
            if (!Matches(current, desired))
            {
                // A profile loader or a mode change replaced our table.
                current.CopyTo(baseline, 0);
                applied = -1;
            }
            else if (applied == percent)
            {
                nextRead = Environment.TickCount64 + 3000;
                return true;
            }
        }

        for (int i = 0; i < desired.Length; i++)
            candidate[i] = (ushort)Math.Round(baseline[i] * (100 - percent) / 100.0);

        if (!SetDeviceGammaRamp(dc, candidate))
            return Reject(percent);
        // Some drivers report success even when they ignore the ramp.
        candidate.CopyTo(desired, 0);
        applied = percent;
        if (!GetDeviceGammaRamp(dc, current) || !Matches(current, desired))
            return Reject(percent);
        nextRead = Environment.TickCount64 + 3000;
        return true;
    }

    private static bool Matches(ushort[] actual, ushort[] expected)
    {
        for (int i = 0; i < actual.Length; i++)
            if (Math.Abs(actual[i] - expected[i]) > 255)
                return false;
        return true;
    }

    private bool Reject(int percent)
    {
        string? device = output;
        Reset();
        output = device;
        rejected = percent;
        Diagnostics.Message($"Display gamma ramp unavailable on {device} at {percent}%. Using window dimming.");
        return false;
    }

    public void Reset()
    {
        if (dc != 0)
        {
            if (applied >= 0 && (!GetDeviceGammaRamp(dc, current) || Matches(current, desired)))
            {
                if (!SetDeviceGammaRamp(dc, baseline))
                    Diagnostics.LastError("SetDeviceGammaRamp (restore)");
            }
            DeleteDC(dc);
        }
        dc = 0;
        applied = rejected = -1;
        output = null;
    }

    [DllImport("gdi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateDCW(string driver, string device, string? port, nint mode);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")]
    private static extern bool GetDeviceGammaRamp(nint dc, [Out] ushort[] ramp);
    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool SetDeviceGammaRamp(nint dc, [In] ushort[] ramp);
}
