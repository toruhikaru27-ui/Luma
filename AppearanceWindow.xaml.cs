using System;
using System.Drawing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Luma;

public partial class AppearanceWindow : Window
{
    private readonly MainWindow panel;
    private readonly Settings settings;
    private readonly bool useBlur;
    private Rectangle area;
    private nint handle;
    private nint glass;
    private double progress;
    private bool animating;
    private TimeSpan? lastFrame;

    internal bool Expanded { get; private set; }

    internal AppearanceWindow(MainWindow panel, Settings settings, Style sliderStyle, bool useBlur)
    {
        InitializeComponent();
        this.panel = panel;
        this.settings = settings;
        this.useBlur = useBlur;
        Owner = panel;
        Topmost = true;
        TransparencySlider.Style = BlurSlider.Style = sliderStyle;
        TransparencySlider.Value = settings.Data.Transparency;
        BlurSlider.Value = settings.Data.Blur;
        TransparencySlider.ValueChanged += UpdateAppearance;
        BlurSlider.ValueChanged += UpdateAppearance;
        Surface.Background = SurfaceBrush(settings.Data.Transparency, useBlur);
        if (!useBlur)
        {
            TransparencySlider.IsEnabled = false;
            DisableBlur();
        }
        SizeChanged += (_, _) => Place();
        Closed += (_, _) =>
        {
            StopAnimation();
            if (glass != 0)
                MainWindow.CloseGlass(glass);
        };
    }

    internal static SolidColorBrush SurfaceBrush(int transparency, bool enabled)
    {
        if (!enabled)
            return new SolidColorBrush(System.Windows.Media.Color.FromRgb(32, 34, 36));

        // Keep the glass clickable even at maximum transparency.
        byte alpha = (byte)Math.Max(1, Math.Round(255 * (100 - transparency) / 100.0));
        return new SolidColorBrush(System.Windows.Media.Color.FromArgb(alpha, 16, 18, 20));
    }

    internal void DisableBlur()
    {
        BlurSlider.IsEnabled = false;
        ToolTipService.SetShowOnDisabled(BlurSlider, true);
        BlurSlider.ToolTip = "Background blur is unavailable.";
    }

    private void UpdateAppearance(object sender, RoutedPropertyChangedEventArgs<double> args)
    {
        settings.Data.Transparency = (int)TransparencySlider.Value;
        settings.Data.Blur = (int)BlurSlider.Value;
        settings.Changed();
        Surface.Background = SurfaceBrush(settings.Data.Transparency, useBlur);
        panel.ApplyTransparency();
        UpdateGlass();
    }

    internal void SetExpanded(bool expanded, Rectangle workArea, bool immediate)
    {
        area = workArea;
        if (expanded == Expanded && (expanded || !IsVisible))
            return;

        Expanded = expanded;
        Surface.IsHitTestVisible = expanded;
        if (expanded && !IsVisible)
        {
            handle = new WindowInteropHelper(this).EnsureHandle();
            Native.SetWindowPos(handle, 0, area.Left, area.Top, 0, 0,
                Native.NoSize | Native.NoZOrder | Native.NoActivate);
            Show();
            UpdateLayout();
            Place();
        }

        if (immediate || !SystemParameters.ClientAreaAnimation)
            FinishAnimation();
        else if (!animating)
        {
            animating = true;
            CompositionTarget.Rendering += Render;
        }
    }

    internal void Reposition(Rectangle workArea)
    {
        area = workArea;
        Place();
    }

    private void Render(object? sender, EventArgs args)
    {
        var now = ((RenderingEventArgs)args).RenderingTime;
        double step = (now - (lastFrame ?? now)).TotalMilliseconds / 220;
        lastFrame = now;
        progress = Math.Clamp(progress + (Expanded ? step : -step), 0, 1);
        if (progress == (Expanded ? 1 : 0))
            FinishAnimation();
        else
            Place();
    }

    private void StopAnimation()
    {
        CompositionTarget.Rendering -= Render;
        animating = false;
        lastFrame = null;
    }

    private void FinishAnimation()
    {
        StopAnimation();
        progress = Expanded ? 1 : 0;
        if (!Expanded)
        {
            Surface.Opacity = 0;
            Hide();
            UpdateGlass();
        }
        else
            Place();
    }

    private void Place()
    {
        if (!IsVisible || handle == 0 || !Native.GetWindowRect(handle, out var window))
            return;
        nint panelHandle = new WindowInteropHelper(panel).Handle;
        if (!Native.GetWindowRect(panelHandle, out var anchor))
            return;

        double scale = Math.Max(96u, Native.GetDpiForWindow(handle)) / 96.0;
        int gap = Math.Max(2, (int)Math.Round(8 * scale));
        double eased = (1 - Math.Cos(Math.PI * progress)) / 2;
        int slide = (int)Math.Round((gap - 1) * (1 - eased));
        var target = Position(area, Taskbar.Rect(anchor), window.Width, window.Height, gap, slide);
        if (target.X != window.Left || target.Y != window.Top)
            Native.SetWindowPos(handle, 0, target.X, target.Y, 0, 0,
                Native.NoSize | Native.NoZOrder | Native.NoActivate | Native.NoOwnerZOrder);
        Surface.Opacity = eased;
        UpdateGlass();
    }

    internal static (int X, int Y) Position(Rectangle area, Rectangle anchor, int width, int height, int gap, int slide)
    {
        int x = anchor.Left + (anchor.Width - width) / 2;
        int y = anchor.Top - height - gap;
        if (y >= area.Top)
            y += slide;
        else if (anchor.Bottom + gap + height <= area.Bottom)
            y = anchor.Bottom + gap - slide;
        else
        {
            y = anchor.Top + (anchor.Height - height) / 2;
            if (anchor.Left - gap - width >= area.Left)
                x = anchor.Left - gap - width + slide;
            else if (anchor.Right + gap + width <= area.Right)
                x = anchor.Right + gap - slide;
            else
                y = anchor.Top - height - gap + slide;
        }
        return (
            Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - width)),
            Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - height)));
    }

    private void UpdateGlass()
    {
        float strength = useBlur && IsVisible ? settings.Data.Blur / 100f * (float)Surface.Opacity : 0;
        if (glass == 0 && strength > 0 && BlurSlider.IsEnabled)
        {
            try
            {
                if (MainWindow.CreateGlass(handle, out glass) < 0)
                    DisableBlur();
            }
            catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
            {
                DisableBlur();
            }
        }
        if (glass != 0 && MainWindow.SetGlass(glass, strength) < 0)
        {
            MainWindow.CloseGlass(glass);
            glass = 0;
            DisableBlur();
        }
    }
}
