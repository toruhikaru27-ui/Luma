using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Text.Json;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Luma;

internal sealed class MonitorSettings
{
    public MonitorSettings() { }

    public int? Brightness { get; set; }
    public int Dimming { get; set; }
}

internal sealed class SettingsData
{
    public SettingsData() { }

    public Dictionary<string, MonitorSettings> Monitors { get; set; } = new();
    public bool AutoStart { get; set; }
    public int Transparency { get; set; } = 77;
    public int Blur { get; set; } = 50;
}

internal sealed class Settings
{
    private static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Luma");
    private static readonly string FilePath = Path.Combine(DirectoryPath, "settings.json");
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private bool dirty;

    public Settings()
    {
        Data = Load();
        saveTimer.Tick += (_, _) => Save();
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            bool enabled = key?.GetValue("Luma") is string;
            if (Data.AutoStart != enabled)
            {
                Data.AutoStart = enabled;
                Changed();
            }
        }
        catch (Exception ex) when (IsAccessError(ex)) { }
    }

    public SettingsData Data { get; }

    public MonitorSettings ForMonitor(string id)
    {
        if (!Data.Monitors.TryGetValue(id, out var value))
            Data.Monitors[id] = value = new MonitorSettings();
        return value;
    }

    public bool SetAutoStart(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (key is null || Environment.ProcessPath is not string executable)
                return false;

            if (enabled)
                key.SetValue("Luma", $"\"{executable}\"", RegistryValueKind.String);
            else
                key.DeleteValue("Luma", throwOnMissingValue: false);

            Data.AutoStart = enabled;
            Changed();
            return true;
        }
        catch (Exception ex) when (IsAccessError(ex)) { return false; }
    }

    public void Changed()
    {
        dirty = true;
        saveTimer.Stop();
        saveTimer.Start();
    }

    public void Save()
    {
        saveTimer.Stop();
        if (!dirty)
            return;

        try
        {
            Directory.CreateDirectory(DirectoryPath);
            string temporary = FilePath + ".tmp";
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, Data);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, FilePath, overwrite: true);
            dirty = false;
        }
        catch (Exception ex) when (IsAccessError(ex)) { }
    }

    private static SettingsData Load()
    {
        try
        {
            using var stream = File.OpenRead(FilePath);
            var data = JsonSerializer.Deserialize<SettingsData>(stream) ?? new SettingsData();
            data.Transparency = Math.Clamp(data.Transparency, 0, 100);
            data.Blur = Math.Clamp(data.Blur, 0, 100);
            var monitors = new Dictionary<string, MonitorSettings>(StringComparer.OrdinalIgnoreCase);
            if (data.Monitors is not null)
            {
                foreach (var (id, value) in data.Monitors)
                {
                    if (value is null)
                        continue;

                    if (value.Brightness is int brightness)
                        value.Brightness = Math.Clamp(brightness, 0, 100);
                    value.Dimming = Math.Clamp(value.Dimming, 0, 95);
                    monitors[id] = value;
                }
            }
            data.Monitors = monitors;
            return data;
        }
        catch (Exception ex) when (ex is JsonException || IsAccessError(ex))
        {
            return new SettingsData();
        }
    }

    private static bool IsAccessError(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException;
}
