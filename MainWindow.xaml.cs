using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Luma;

public partial class MainWindow : Window
{
    private const double ControlsWidth = 408;
    private const double MenuWidth = 248;
    private double controlsHeight;
    private readonly DispatcherTimer dismiss = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private nint handle;
    private nint panelMonitor;
    private System.Drawing.Rectangle panelArea;
    private bool exiting;
    private Edge edge;
    private double progress;
    private TimeSpan? lastFrame;
    private bool animating;
    private AppearanceWindow? appearanceWindow;
    private bool IsPanelOpen { get; set; }

    private readonly bool useBlur;
    private bool acrylicApplied;
    private nint glass;
    private readonly Settings settings;
    private bool blurUnavailable;

    private MainWindow(Settings settings, bool useSystemAcrylic)
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(AnchorPanelResize);
        this.settings = settings;
        useBlur = useSystemAcrylic;
        Closed += (_, _) =>
        {
            if (glass != 0)
                CloseGlass(glass);
            glass = 0;
        };
        ApplyTransparency();

        PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape)
                return;
            HidePanel();
            args.Handled = true;
        };
        dismiss.Tick += (_, _) =>
        {
            dismiss.Stop();
            if (!IsActive && appearanceWindow?.IsActive != true)
                HidePanel();
        };
        Activated += (_, _) => dismiss.Stop();
        Deactivated += (_, _) =>
        {
            if (IsVisible)
                dismiss.Start();
        };
        SizeChanged += (_, _) =>
        {
            // SizeToContent can resize the HWND after WPF raises SizeChanged.
            if (IsVisible)
                Dispatcher.InvokeAsync(Place, DispatcherPriority.Loaded);
        };
        DpiChanged += (_, _) =>
        {
            if (IsVisible)
                Dispatcher.InvokeAsync(RefreshPosition, DispatcherPriority.Loaded);
        };
        Closing += (_, args) =>
        {
            if (exiting)
                return;
            args.Cancel = true;
            HidePanel();
        };
    }

    internal static MainWindow Create(Settings settings) => new(settings, IsSystemAcrylicEnabled());

    private void ToggleAppearance(object sender, RoutedEventArgs args)
    {
        if (appearanceWindow is null)
        {
            appearanceWindow = new AppearanceWindow(this, settings, (Style)Resources["ControlSlider"], useBlur);
            appearanceWindow.Activated += (_, _) => dismiss.Stop();
            appearanceWindow.Deactivated += (_, _) =>
            {
                if (IsVisible && !IsActive)
                    dismiss.Start();
            };
            appearanceWindow.PreviewKeyDown += (_, keyArgs) =>
            {
                if (keyArgs.Key != Key.Escape)
                    return;
                Activate();
                SetAppearanceOpen(false);
                keyArgs.Handled = true;
            };
        }
        SetAppearanceOpen(!appearanceWindow.Expanded);
    }

    private void SetAppearanceOpen(bool open, bool immediate = false)
    {
        if (appearanceWindow is null)
            return;
        appearanceWindow.SetExpanded(open, panelArea, immediate);
        System.Windows.Automation.AutomationProperties.SetItemStatus(AppearanceButton, open ? "Expanded" : "Collapsed");
        Tween(AppearanceRotation, RotateTransform.AngleProperty, open ? 26 : 0, 220,
            new SineEase { EasingMode = EasingMode.EaseInOut });
    }

    private nint AnchorPanelResize(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int windowPositionChanging = 0x0046;
        if (message != windowPositionChanging || !IsVisible || panelMonitor == 0 ||
            ControlsView.Visibility != Visibility.Visible)
            return 0;

        var position = Marshal.PtrToStructure<WindowPosition>(lParam);
        if ((position.Flags & Native.NoSize) != 0 || position.Width <= 0 || position.Height <= 0)
            return 0;

        // Keep the taskbar edge fixed in the native resize itself.
        (position.X, position.Y) = Taskbar.Position(panelArea, edge, position.Width, position.Height);
        position.Flags &= ~Native.NoMove;
        Marshal.StructureToPtr(position, lParam, false);
        return 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPosition
    {
        public nint Window, InsertAfter;
        public int X, Y, Width, Height;
        public uint Flags;
    }

    internal void ApplyTransparency()
    {
        PanelSurface.Background = AppearanceWindow.SurfaceBrush(settings.Data.Transparency, useBlur);
        UpdateBackdrop();
    }

    internal void SetDisplays(IReadOnlyList<MonitorRow> rows)
    {
        SingleDisplay.DataContext = rows.Count == 1 ? rows[0] : null;
        SingleDisplay.Visibility = rows.Count == 1 ? Visibility.Visible : Visibility.Collapsed;
        MonitorItems.Tag = rows.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        MonitorItems.ItemsSource = rows;
        NoDisplays.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void SetAutoStart(bool enabled)
    {
        StartupCheck.Visibility = enabled ? Visibility.Visible : Visibility.Hidden;
        System.Windows.Automation.AutomationProperties.SetItemStatus(StartupButton, enabled ? "Enabled" : "Disabled");
    }

    private void ShowControls(object sender, RoutedEventArgs args) => Open(panelMonitor);

    internal void Toggle(nint display, bool menu)
    {
        if (IsPanelOpen && display == panelMonitor && menu == (TrayMenu.Visibility == Visibility.Visible))
            HidePanel();
        else
            ShowView(display, menu);
    }

    internal void Open(nint display) => ShowView(display, false);

    private void ShowView(nint display, bool menu)
    {
        bool newLocation = display != panelMonitor;
        if (!UpdateMonitor(display))
            return;
        if (menu || newLocation)
            SetAppearanceOpen(false, immediate: true);
        if (newLocation || menu != (TrayMenu.Visibility == Visibility.Visible))
        {
            StopAnimation();
            progress = 0;
            ApplyFade();
        }
        if (menu)
        {
            // Measure the brightness view without drawing it, including expanded appearance settings.
            ControlsView.Visibility = Visibility.Hidden;
            ControlsView.Measure(new Size(ControlsWidth - PanelSurface.BorderThickness.Left -
                PanelSurface.BorderThickness.Right, double.PositiveInfinity));
            controlsHeight = ControlsView.DesiredSize.Height + PanelSurface.BorderThickness.Top +
                PanelSurface.BorderThickness.Bottom;
        }
        ControlsView.Visibility = menu ? Visibility.Collapsed : Visibility.Visible;
        TrayMenu.Visibility = menu ? Visibility.Visible : Visibility.Collapsed;
        Width = menu ? MenuWidth : ControlsWidth;
        dismiss.Stop();

        handle = new WindowInteropHelper(this).EnsureHandle();
        if (!IsVisible)
        {
            Native.SetWindowPos(handle, 0, panelArea.Left, panelArea.Top, 0, 0,
                Native.NoSize | Native.NoZOrder | Native.NoActivate);
        }

        IsPanelOpen = true;
        SetHeightLimit();
        Show();
        UpdateLayout();
        Place();
        Raise();
        Activate();
        if (menu) Keyboard.Focus(TrayMenu);
        if (useBlur && !acrylicApplied)
            SetBlur(true);
        Animate();
    }

    internal void HidePanel()
    {
        dismiss.Stop();
        if (!IsPanelOpen)
            return;
        IsPanelOpen = false;
        SetAppearanceOpen(false);
        Animate();
    }

    internal void CloseForExit()
    {
        exiting = true;
        dismiss.Stop();
        StopAnimation();
        appearanceWindow?.Close();
        Close();
    }

    private bool UpdateMonitor(nint display)
    {
        if (!Native.TryGetMonitor(display, out var info))
            return false;
        panelMonitor = display;
        var screen = Taskbar.Rect(info.Bounds);
        var work = Taskbar.Rect(info.WorkArea);
        var bar = Taskbar.Find(display, info.Bounds);
        edge = Taskbar.Detect(screen, work, bar);
        panelArea = Taskbar.AvailableArea(screen, work, bar, edge);
        return true;
    }

    internal void RefreshPosition()
    {
        if (!IsVisible)
            return;
        if (!UpdateMonitor(panelMonitor))
        {
            HidePanel();
            return;
        }

        SetHeightLimit();
        Place();
    }

    private void Animate()
    {
        if (!SystemParameters.ClientAreaAnimation || progress == (IsPanelOpen ? 1 : 0))
        {
            FinishAnimation();
            return;
        }
        if (animating)
            return;
        animating = true;
        CompositionTarget.Rendering += RenderFade;
    }

    private void RenderFade(object? sender, EventArgs args)
    {
        var now = ((RenderingEventArgs)args).RenderingTime;
        double duration = IsPanelOpen ? 220 : 167;
        double step = (now - (lastFrame ?? now)).TotalMilliseconds / duration;
        lastFrame = now;
        progress = Math.Clamp(progress + (IsPanelOpen ? step : -step), 0, 1);
        if (progress == (IsPanelOpen ? 1 : 0))
            FinishAnimation();
        else
            ApplyFade();
    }

    private void StopAnimation()
    {
        CompositionTarget.Rendering -= RenderFade;
        animating = false;
        lastFrame = null;
    }

    private void FinishAnimation()
    {
        StopAnimation();
        progress = IsPanelOpen ? 1 : 0;
        ApplyFade();
        if (!IsPanelOpen)
        {
            Hide();
            if (acrylicApplied)
                SetBlur(false);
        }
    }

    private void ApplyFade()
    {
        Flyout.Opacity = progress * progress * (3 - 2 * progress);
        if (acrylicApplied)
            UpdateBackdrop();
    }

    private static void Tween(Animatable target, DependencyProperty property, double value, int ms,
        IEasingFunction? easing = null)
    {
        if (!SystemParameters.ClientAreaAnimation)
        {
            target.BeginAnimation(property, null);
            target.SetValue(property, value);
            return;
        }
        target.BeginAnimation(property, new DoubleAnimation(value, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = easing ?? new QuadraticEase { EasingMode = EasingMode.EaseOut }
        });
    }

    private static void Grow(FrameworkElement element, double x, double y, int ms, IEasingFunction? easing = null)
    {
        if (element.RenderTransform is not ScaleTransform scale || scale.IsFrozen)
        {
            scale = new ScaleTransform();
            element.RenderTransform = scale;
        }
        Tween(scale, ScaleTransform.ScaleXProperty, x, ms, easing);
        Tween(scale, ScaleTransform.ScaleYProperty, y, ms, easing);
    }

    private void ButtonHover(object sender, MouseEventArgs args)
    {
        var button = (Button)sender;
        bool hot = args.RoutedEvent == MouseEnterEvent;
        if (button.Template.FindName("Hover", button) is Border layer)
        {
            double opacity = hot ? .16 : 0;
            if (SystemParameters.ClientAreaAnimation)
                layer.BeginAnimation(OpacityProperty, new DoubleAnimation(opacity,
                    TimeSpan.FromMilliseconds(hot ? 100 : 150)));
            else
            {
                layer.BeginAnimation(OpacityProperty, null);
                layer.Opacity = opacity;
            }
        }
        if (button == CloseButton)
            Grow(CloseIcon, hot ? 1.12 : 1, hot ? 1.12 : 1, 120);
    }

    internal void Raise()
    {
        if (IsVisible && handle != 0 &&
            !Native.SetWindowPos(handle, Native.Topmost, 0, 0, 0, 0,
                Native.NoSize | Native.NoMove | Native.NoActivate | Native.NoOwnerZOrder))
            Diagnostics.LastError("SetWindowPos (Luma panel)");
        if (acrylicApplied)
            UpdateBackdrop();
    }

    private void UpdateBackdrop()
    {
        float strength = acrylicApplied ? settings.Data.Blur / 100f * (float)Flyout.Opacity : 0;
        if (glass != 0 && SetGlass(glass, strength) < 0)
        {
            CloseGlass(glass);
            glass = 0;
            acrylicApplied = false;
            MarkBlurUnavailable();
        }
    }

    private void SetBlur(bool enabled)
    {
        if (enabled && glass == 0 && !blurUnavailable)
        {
            try
            {
                if (CreateGlass(handle, out glass) < 0)
                    MarkBlurUnavailable();
            }
            catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
            {
                MarkBlurUnavailable();
            }
        }
        acrylicApplied = enabled && glass != 0;
        UpdateBackdrop();
    }

    private void MarkBlurUnavailable()
    {
        blurUnavailable = true;
        appearanceWindow?.DisableBlur();
    }

    [DllImport("Luma.Glass.dll")]
    internal static extern int CreateGlass(nint window, out nint result);

    [DllImport("Luma.Glass.dll")]
    internal static extern int SetGlass(nint instance, float strength);

    [DllImport("Luma.Glass.dll")]
    internal static extern void CloseGlass(nint instance);

    private static bool IsSystemAcrylicEnabled()
    {
        if (SystemParameters.HighContrast)
            return false;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("EnableTransparency") is not 0;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or System.IO.IOException)
        {
            return false;
        }
    }

    private void ClosePanel(object sender, RoutedEventArgs args) => HidePanel();

    private void SetHeightLimit()
    {
        double dpiScale = Math.Max(96u, Native.GetDpiForWindow(handle)) / 96.0;
        MaxHeight = Math.Max(70, (panelArea.Height - 16) / dpiScale);
    }

    // The native backdrop extends beyond the rounded WPF border on layered windows.
    private (int Width, int Height, int Diameter) clipSize;

    private void ClipBackdrop(int width, int height, double dpi)
    {
        int diameter = (int)Math.Round(16 * dpi);
        if (!useBlur || width <= 0 || height <= 0 || clipSize == (width, height, diameter))
            return;

        nint region = CreateRoundRectRgn(0, 0, width + 1, height + 1, diameter, diameter);
        if (region == 0)
            return;
        if (SetWindowRgn(handle, region, true) == 0)
            DeleteObject(region);
        else
            clipSize = (width, height, diameter); // Windows now owns the region.
    }

    [DllImport("gdi32.dll")]
    private static extern nint CreateRoundRectRgn(int x1, int y1, int x2, int y2, int width, int height);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint obj);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(nint window, nint region, bool redraw);

    private void Place()
    {
        if (!IsVisible || handle == 0 || !Native.GetWindowRect(handle, out var window))
            return;

        var (x, y) = Taskbar.Position(panelArea, edge,
            window.Width, window.Height);
        double dpi = Math.Max(96u, Native.GetDpiForWindow(handle)) / 96.0;
        if (TrayMenu.Visibility == Visibility.Visible)
        {
            int panelWidth = (int)Math.Round(ControlsWidth * dpi);
            int panelHeight = (int)Math.Round(Math.Min(controlsHeight, MaxHeight) * dpi);
            var (panelX, panelY) = Taskbar.Position(panelArea, edge, panelWidth, panelHeight);
            if (edge is Edge.Top or Edge.Bottom)
                x = Math.Clamp(panelX + (panelWidth - window.Width) / 2, panelArea.Left,
                    Math.Max(panelArea.Left, panelArea.Right - window.Width));
            else
                y = Math.Clamp(panelY + (panelHeight - window.Height) / 2, panelArea.Top,
                    Math.Max(panelArea.Top, panelArea.Bottom - window.Height));
        }
        ClipBackdrop(window.Width, window.Height, dpi);
        if (!Native.SetWindowPos(handle, 0, x, y, 0, 0,
                Native.NoSize | Native.NoActivate | Native.NoZOrder | Native.NoOwnerZOrder))
            Diagnostics.LastError("SetWindowPos (Luma panel position)");
        if (acrylicApplied)
            UpdateBackdrop();
        appearanceWindow?.Reposition(panelArea);
    }
}
