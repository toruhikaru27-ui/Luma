using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Luma;

internal sealed class MonitorRow : INotifyPropertyChanged
{
    private readonly Settings settings;
    private readonly MonitorSettings saved;
    private readonly Action raisePanel;
    private readonly Action updateDimming;
    public bool Attached => display.HasValue;
    private readonly OutputDimming outputDimming = new();
    private readonly DimmingOverlay overlay = new();
    private readonly DispatcherTimer throttle = new() { Interval = TimeSpan.FromMilliseconds(110) };
    private Display? display;
    private BrightnessReading? hardware;
    private int revision;
    private bool busy;
    private bool probing;
    private int? queued;
    private int hardwarePercent;
    private string? hardwareName;

    public MonitorRow(Settings settings, string id, Action raisePanel, Action updateDimming)
    {
        this.settings = settings;
        this.raisePanel = raisePanel;
        this.updateDimming = updateDimming;
        saved = settings.ForMonitor(id);
        throttle.Tick += (_, _) =>
        {
            throttle.Stop();
            StartWork();
        };
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public string Name => hardwareName ?? display?.Name ?? "Монитор";
    public bool HasHardware => hardware is not null;

    public int HardwarePercent
    {
        get => hardwarePercent;
        set
        {
            if (!HasHardware || value == hardwarePercent)
                return;

            hardwarePercent = value;
            saved.Brightness = queued = value;
            settings.Changed();
            Notify();
            if (!throttle.IsEnabled)
                throttle.Start();
        }
    }

    public int DimmingPercent
    {
        get => saved.Dimming;
        set
        {
            value = Math.Clamp(value, 0, 95);
            if (saved.Dimming == value)
                return;

            saved.Dimming = value;
            settings.Changed();
            updateDimming();
            Notify();
        }
    }

    public void Attach(Display target)
    {
        display = target;
        revision++;
        hardwareName = null;
        SetHardware(null);
        queued = null;
        throttle.Stop();
        probing = true;
        Notify(nameof(Name));

        StartWork();
    }

    public void Detach()
    {
        outputDimming.Reset();
        display = null;
        revision++;
        probing = false;
        queued = null;
        throttle.Stop();
        overlay.Dispose();
    }

    public bool RepairOverlay(int common, bool reapplyAlpha)
    {
        if (display is not Display target)
            return true;
        int remaining = Math.Clamp((int)Math.Round(100.0 * (saved.Dimming - common) / (100 - common)), 0, 95);
        if (remaining == 0)
        {
            outputDimming.Reset();
            overlay.Dispose();
            return true;
        }
        if (!Native.TryGetMonitor(target.Handle, out var monitor))
        {
            Diagnostics.LastError("GetMonitorInfoW (dimming)");
            outputDimming.Reset();
            overlay.Dispose();
            return false;
        }
        if (outputDimming.Apply(monitor.Device, remaining, reapplyAlpha))
        {
            overlay.Dispose();
            return true;
        }
        if (overlay.Apply(monitor.Bounds, remaining, reapplyAlpha))
            raisePanel();
        return true;
    }



    private async void StartWork()
    {
        if (busy || display is not Display target || (!probing && queued is null))
            return;

        busy = true;
        int currentRevision = revision;
        bool probe = probing;
        probing = false;
        int? desired = probe ? saved.Brightness : queued;
        queued = null;
        var current = hardware;

        try
        {
            var reading = await Task.Run(() =>
            {
                if (!Displays.IsCurrent(target))
                    return null;

                var endpoint = probe ? Brightness.Probe(target) : current;
                if (endpoint is null || desired is not int percent || (probe && endpoint.Percent == percent))
                    return endpoint;
                if (endpoint.Write(target, percent) is int applied)
                    return endpoint with { Percent = applied };
                return null;
            });

            if (revision != currentRevision)
                return;

            if (reading is null)
            {
                queued = null;
                throttle.Stop();
                SetHardware(null);
                return;
            }

            if (probe && saved.Brightness is null)
            {
                saved.Brightness = reading.Percent;
                settings.Changed();
            }

            SetHardware(reading);
            if (probe && target.Name.StartsWith("Монитор ", StringComparison.Ordinal) &&
                !string.IsNullOrWhiteSpace(reading.Name))
            {
                hardwareName = reading.Name;
                Notify(nameof(Name));
            }
        }
        finally
        {
            busy = false;
            if (probing || (!throttle.IsEnabled && queued is not null))
                StartWork();
        }
    }

    private void SetHardware(BrightnessReading? reading)
    {
        bool changed = HasHardware != (reading is not null);
        hardware = reading;
        if (reading is not null && queued is null)
        {
            hardwarePercent = reading.Percent;
            Notify(nameof(HardwarePercent));
        }

        if (changed)
            Notify(nameof(HasHardware));
    }

    private void Notify([CallerMemberName] string? property = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
