using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Luma;

public partial class App : Application
{
    private readonly Dictionary<string, MonitorRow> rows = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer displayChanges = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private readonly DispatcherTimer overlayChanges = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly DispatcherTimer overlayWatchdog = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) };
    private readonly DesktopDimming desktopDimming = new();
    private Mutex? mutex;
    private Settings? settings;
    private MainWindow? panel;
    private Forms.NotifyIcon? tray;
    private Icon? trayIcon;
    private OverlayEvents? overlayEvents;
    private bool sessionLocked;
    private bool displaySuspended;
    private bool ownsMutex;
    private bool listening;
    private volatile bool exiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        mutex = new Mutex(initiallyOwned: true, @"Local\Luma.Brightness", out ownsMutex);
        if (!ownsMutex)
        {
            Shutdown();
            return;
        }

        var preferences = new Settings();
        var window = Luma.MainWindow.Create(preferences);
        settings = preferences;
        panel = window;
        MainWindow = window;
        CreateTray(window, preferences);

        displayChanges.Tick += (_, _) =>
        {
            displayChanges.Stop();
            if (!sessionLocked && !displaySuspended)
                RefreshDisplays();
        };
        overlayChanges.Tick += (_, _) =>
        {
            overlayChanges.Stop();
            RepairOverlays();
        };
        overlayWatchdog.Tick += (_, _) => RepairOverlays();
        overlayEvents = new OverlayEvents(QueueOverlayRepair);
        window.DpiChanged += (_, _) => QueueOverlayRepair();
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        listening = true;
        RefreshDisplays();
        overlayWatchdog.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        exiting = true;
        if (listening)
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
        }

        displayChanges.Stop();
        overlayChanges.Stop();
        overlayWatchdog.Stop();
        overlayEvents?.Dispose();
        foreach (var row in rows.Values)
            row.Detach();
        desktopDimming.Dispose();
        DimmingOverlay.Unregister();
        tray?.Dispose();
        trayIcon?.Dispose();
        settings?.Save();
        if (ownsMutex)
            mutex?.ReleaseMutex();
        mutex?.Dispose();
        base.OnExit(e);
    }

    private void CreateTray(MainWindow window, Settings preferences)
    {
        trayIcon = new Icon(typeof(App), "tray.ico");
        window.SetAutoStart(preferences.Data.AutoStart);
        window.StartupButton.Click += (_, _) =>
        {
            if (preferences.SetAutoStart(!preferences.Data.AutoStart))
                window.SetAutoStart(preferences.Data.AutoStart);
            window.HidePanel();
        };
        window.ResetButton.Click += (_, _) =>
        {
            ResetDimming(preferences);
            window.HidePanel();
        };
        window.ExitButton.Click += (_, _) =>
        {
            window.CloseForExit();
            Shutdown();
        };
        tray = new Forms.NotifyIcon
        {
            Text = "Luma",
            Icon = trayIcon,
            Visible = true
        };
        tray.MouseUp += (_, args) =>
        {
            if (args.Button is Forms.MouseButtons.Left or Forms.MouseButtons.Right)
                window.Toggle(Taskbar.ClickMonitor(), args.Button == Forms.MouseButtons.Right);
        };
    }

    private void ResetDimming(Settings preferences)
    {
        foreach (var row in rows.Values)
            row.DimmingPercent = 0;
        foreach (var entry in preferences.Data.Monitors.Values)
        {
            if (entry.Dimming == 0)
                continue;
            entry.Dimming = 0;
            preferences.Changed();
        }
    }

    private void RefreshDisplays()
    {
        if (settings is not Settings preferences || panel is not MainWindow window)
            return;

        List<Display> displays;
        try { displays = Displays.Enumerate(); }
        catch (Win32Exception error)
        {
            Diagnostics.Win32("EnumDisplayMonitors", error.NativeErrorCode);
            return;
        }

        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visible = new List<MonitorRow>(displays.Count);
        foreach (var display in displays)
        {
            if (!active.Add(display.Id))
                continue;
            if (!rows.TryGetValue(display.Id, out var row))
                rows[display.Id] = row = new MonitorRow(preferences, display.Id, RestoreLumaZOrder, () => RepairOverlays());
            row.Attach(display);
            visible.Add(row);
        }

        foreach (var (id, row) in rows)
        {
            if (!active.Contains(id))
                row.Detach();
        }

        window.SetDisplays(visible);
        window.RefreshPosition();
        RepairOverlays(reapplyAlpha: true);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs args) => ScheduleRefresh();

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs args)
    {
        if (args.Mode is not (PowerModes.Suspend or PowerModes.Resume) || exiting)
            return;
        Dispatcher.InvokeAsync(() =>
        {
            if (exiting)
                return;
            displaySuspended = args.Mode == PowerModes.Suspend;
            UpdateRecoveryState();
        });
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs args)
    {
        if (args.Reason is not (SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock) || exiting)
            return;
        Dispatcher.InvokeAsync(() =>
        {
            if (exiting)
                return;
            sessionLocked = args.Reason == SessionSwitchReason.SessionLock;
            UpdateRecoveryState();
        });
    }

    private void UpdateRecoveryState()
    {
        if (sessionLocked || displaySuspended)
        {
            overlayChanges.Stop();
            overlayWatchdog.Stop();
            return;
        }
        overlayWatchdog.Start();
        ScheduleRefresh();
    }

    private void QueueOverlayRepair()
    {
        if (!exiting && !sessionLocked && !displaySuspended && !overlayChanges.IsEnabled)
            overlayChanges.Start();
    }

    private void RepairOverlays(bool reapplyAlpha = false)
    {
        if (exiting || sessionLocked || displaySuspended)
            return;
        int minimum = 95;
        int count = 0;
        foreach (var row in rows.Values)
        {
            if (!row.Attached)
                continue;
            count++;
            minimum = Math.Min(minimum, Math.Clamp(row.DimmingPercent, 0, 95));
        }
        int common = desktopDimming.Apply(count == 0 ? 0 : minimum, reapplyAlpha);
        bool displaysCurrent = true;
        foreach (var row in rows.Values)
            displaysCurrent &= row.RepairOverlay(common, reapplyAlpha);
        if (!displaysCurrent && !reapplyAlpha && !displayChanges.IsEnabled)
            ScheduleRefresh();
    }

    private void RestoreLumaZOrder()
    {
        panel?.Raise();
    }

    private void ScheduleRefresh()
    {
        if (exiting)
            return;

        Dispatcher.InvokeAsync(() =>
        {
            if (exiting)
                return;
            displayChanges.Stop();
            displayChanges.Start();
        });
    }

}
