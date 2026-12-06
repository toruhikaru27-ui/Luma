using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Luma;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer dismiss = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private nint handle;
    private Native.Point trayPoint;
    private Native.MonitorInfo monitor;
    private bool exiting;

    private bool acrylicApplied;

    private MainWindow(bool useSystemAcrylic)
    {
        InitializeComponent();
        if (useSystemAcrylic)
        {
            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                CaptionHeight = 0,
                ResizeBorderThickness = new Thickness(0),
                GlassFrameThickness = WindowChrome.GlassFrameCompleteThickness,
                UseAeroCaptionButtons = false
            });
        }
        else
        {
            AllowsTransparency = true;
        }

        dismiss.Tick += (_, _) => HidePanel();
        Activated += (_, _) => dismiss.Stop();
        Deactivated += (_, _) =>
        {
            if (IsVisible)
                dismiss.Start();
        };
        SizeChanged += (_, _) => Place();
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

    internal static MainWindow Create()
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621) && IsSystemAcrylicEnabled())
        {
            var window = new MainWindow(useSystemAcrylic: true);
            _ = new WindowInteropHelper(window).EnsureHandle();
            if (window.acrylicApplied)
                return window;

            window.CloseForExit();
        }

        return new MainWindow(useSystemAcrylic: false);
    }

    internal void SetDisplays(IReadOnlyList<MonitorRow> rows)
    {
        MonitorItems.ItemsSource = rows;
        NoDisplays.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void Open()
    {
        dismiss.Stop();
        if (Native.GetCursorPos(out var cursor))
            trayPoint = cursor;
        if (!Native.TryGetMonitor(Native.MonitorFromPoint(trayPoint, 2), out monitor))
            return;

        handle = new WindowInteropHelper(this).EnsureHandle();
        if (!IsVisible)
        {
            var area = monitor.WorkArea;
            Native.SetWindowPos(handle, 0, area.Left, area.Top, 0, 0,
                Native.NoSize | Native.NoZOrder | Native.NoActivate);
        }

        SetHeightLimit();
        Show();
        UpdateLayout();
        Place();
        Raise();
        Activate();
    }

    internal void HidePanel()
    {
        dismiss.Stop();
        Hide();
    }

    internal void CloseForExit()
    {
        exiting = true;
        dismiss.Stop();
        Close();
    }

    internal void RefreshPosition()
    {
        if (!IsVisible || !Native.TryGetMonitor(Native.MonitorFromPoint(trayPoint, 2), out monitor))
            return;

        SetHeightLimit();
        Place();
    }

    internal void Raise()
    {
        if (IsVisible && handle != 0 &&
            !Native.SetWindowPos(handle, Native.Topmost, 0, 0, 0, 0,
                Native.NoSize | Native.NoMove | Native.NoActivate | Native.NoOwnerZOrder))
            Diagnostics.LastError("SetWindowPos (Luma panel)");
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (AllowsTransparency ||
            PresentationSource.FromVisual(this) is not HwndSource source ||
            source.CompositionTarget is not HwndTarget target)
            return;

        const uint immersiveDarkMode = 20, cornerPreference = 33, borderColor = 34, systemBackdrop = 38;
        const int round = 2, desktopAcrylic = 3, noBorder = unchecked((int)0xFFFFFFFE);
        SetDwmAttribute(source.Handle, immersiveDarkMode, 1);
        if (SetDwmAttribute(source.Handle, systemBackdrop, desktopAcrylic) != 0)
            return;

        SetDwmAttribute(source.Handle, cornerPreference, round);
        SetDwmAttribute(source.Handle, borderColor, noBorder);
        target.BackgroundColor = Colors.Transparent;
        PanelSurface.CornerRadius = new CornerRadius(8);
        PanelSurface.Background = new SolidColorBrush(Color.FromArgb(68, 80, 45, 24));
        acrylicApplied = true;
    }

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
        MaxHeight = Math.Max(70, (monitor.WorkArea.Height - 16) / dpiScale);
    }

    private void Place()
    {
        if (!IsVisible || handle == 0 || !Native.GetWindowRect(handle, out var window))
            return;

        var area = monitor.WorkArea;
        var screen = monitor.Bounds;
        const int gap = 8;
        int x = trayPoint.X - window.Width / 2;
        int y = trayPoint.Y - window.Height / 2;

        if (trayPoint.Y >= area.Bottom || area.Bottom < screen.Bottom)
            y = area.Bottom - window.Height - gap;
        else if (trayPoint.Y < area.Top || area.Top > screen.Top)
            y = area.Top + gap;
        else if (trayPoint.X < area.Left || area.Left > screen.Left)
            x = area.Left + gap;
        else if (trayPoint.X >= area.Right || area.Right < screen.Right)
            x = area.Right - window.Width - gap;
        else
            y = area.Bottom - window.Height - gap;

        x = Math.Clamp(x, area.Left + gap, Math.Max(area.Left + gap, area.Right - window.Width - gap));
        y = Math.Clamp(y, area.Top + gap, Math.Max(area.Top + gap, area.Bottom - window.Height - gap));
        if (!Native.SetWindowPos(handle, 0, x, y, 0, 0,
                Native.NoSize | Native.NoActivate | Native.NoZOrder | Native.NoOwnerZOrder))
            Diagnostics.LastError("SetWindowPos (Luma panel position)");
    }

    private static int SetDwmAttribute(nint window, uint attribute, int value) =>
        DwmSetWindowAttribute(window, attribute, in value, sizeof(int));

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, uint attribute, in int value, uint size);
}
