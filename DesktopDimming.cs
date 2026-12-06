using System;
using System.Runtime.InteropServices;

namespace Luma;

internal sealed class DesktopDimming : IDisposable
{
    private bool initialized;
    private int owned;
    private long nextRead;
    private readonly float[] current = new float[25];

    private static float[] Matrix(int percent)
    {
        var matrix = new float[25];
        matrix[0] = matrix[6] = matrix[12] = (100 - percent) / 100f;
        matrix[18] = matrix[24] = 1;
        return matrix;
    }

    public int Apply(int percent, bool refresh)
    {
        if (percent == 0 && owned == 0)
            return 0;
        long now = Environment.TickCount64;
        if (!refresh && percent == owned && now < nextRead)
            return owned;
        if (!initialized && now < nextRead && !refresh)
            return 0;
        nextRead = now + 3000;
        if (!initialized && !(initialized = MagInitialize()))
        {
            Diagnostics.LastError(nameof(MagInitialize));
            return 0;
        }
        if (!MagGetFullscreenColorEffect(current))
        {
            Diagnostics.LastError(nameof(MagGetFullscreenColorEffect));
            return owned;
        }

        // Another accessibility tool can replace the desktop-wide effect.
        if (!current.AsSpan().SequenceEqual(Matrix(owned)))
        {
            owned = 0;
            if (!current.AsSpan().SequenceEqual(Matrix(0)))
                return 0;
        }
        if (percent != owned)
        {
            if (!MagSetFullscreenColorEffect(Matrix(percent)))
            {
                Diagnostics.LastError(nameof(MagSetFullscreenColorEffect));
                return owned;
            }
            owned = percent;
        }
        return owned;
    }

    public void Dispose()
    {
        if (!initialized)
            return;
        Apply(0, true);
        MagUninitialize();
        initialized = false;
    }

    [DllImport("Magnification.dll", SetLastError = true)]
    private static extern bool MagInitialize();
    [DllImport("Magnification.dll")]
    private static extern bool MagUninitialize();
    [DllImport("Magnification.dll", SetLastError = true)]
    private static extern bool MagGetFullscreenColorEffect([Out] float[] matrix);
    [DllImport("Magnification.dll", SetLastError = true)]
    private static extern bool MagSetFullscreenColorEffect([In] float[] matrix);
}
