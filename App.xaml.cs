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
    private Mutex? mutex;
    private Settings? settings;
    private MainWindow? panel;
    private Forms.NotifyIcon? tray;
    private Forms.ContextMenuStrip? menu;
    private Icon? trayIcon;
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
        var window = Luma.MainWindow.Create();
        settings = preferences;
        panel = window;
        MainWindow = window;
        CreateTray(window, preferences);

        displayChanges.Tick += (_, _) =>
        {
            displayChanges.Stop();
            RefreshDisplays();
        };
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        listening = true;
        RefreshDisplays();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        exiting = true;
        if (listening)
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        }

        displayChanges.Stop();
        foreach (var row in rows.Values)
            row.Detach();
        DimmingOverlay.Unregister();
        tray?.Dispose();
        menu?.Dispose();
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
        var context = new Forms.ContextMenuStrip();
        var startWithWindows = new Forms.ToolStripMenuItem("Запускать вместе с Windows")
        {
            Checked = preferences.Data.AutoStart
        };
        startWithWindows.Click += (_, _) =>
        {
            if (preferences.SetAutoStart(!startWithWindows.Checked))
                startWithWindows.Checked = preferences.Data.AutoStart;
        };

        context.Items.Add("Открыть", null, (_, _) =>
            Dispatcher.InvokeAsync(window.Open, DispatcherPriority.Background));
        context.Items.Add(startWithWindows);
        context.Items.Add("Сбросить программное затемнение", null, (_, _) => ResetDimming(preferences));
        context.Items.Add("Выйти", null, (_, _) =>
        {
            window.CloseForExit();
            Shutdown();
        });
        menu = context;
        tray = new Forms.NotifyIcon
        {
            Text = "Luma",
            Icon = trayIcon,
            ContextMenuStrip = context,
            Visible = true
        };
        tray.MouseDown += (_, args) =>
        {
            if (args.Button != Forms.MouseButtons.Left)
                return;
            if (window.IsVisible)
                window.HidePanel();
            else
                window.Open();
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
        catch (Win32Exception) { return; }

        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visible = new List<MonitorRow>(displays.Count);
        foreach (var display in displays)
        {
            if (!active.Add(display.Id))
                continue;
            if (!rows.TryGetValue(display.Id, out var row))
                rows[display.Id] = row = new MonitorRow(preferences, display.Id, window.Raise);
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
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs args) => ScheduleRefresh();

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs args)
    {
        if (args.Mode == PowerModes.Resume)
            ScheduleRefresh();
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
