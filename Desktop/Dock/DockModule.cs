using System.Windows;
using Shamsa.Services;

namespace Shamsa.Desktop.Dock;

/// <summary>macOS-style glass dock on the primary monitor.</summary>
public sealed class DockModule : IDesktopModule
{
    private readonly Dictionary<string,DockWindow> _windows = new();
    private DesktopSettings? _settings;
    private void DisplaysChanged(object? sender, EventArgs e) =>
        Application.Current?.Dispatcher.BeginInvoke(() => { if (_settings != null) Apply(_settings); });

    public string Id => "dock";
    public string DisplayName => "داک";
    public bool IsRunning => _windows.Count != 0;

    public void Apply(DesktopSettings settings)
    {
        if (!settings.Enabled || !settings.Dock.Enabled) { Stop(); return; }
        try
        {
            if (_settings == null) Microsoft.Win32.SystemEvents.DisplaySettingsChanged += DisplaysChanged;
            _settings = settings;
            var devices = settings.Dock.EveryDisplay ? DesktopDisplay.Screens().Select(s => s.DeviceName).ToArray()
                : new[] { DesktopDisplay.Target(settings).DeviceName };
            foreach (var old in _windows.Keys.Except(devices).ToArray())
            {
                _windows[old].Close();
                _windows.Remove(old);
            }
            foreach (var device in devices)
            {
                if (_windows.TryGetValue(device,out var current)) { current.ApplySettings(settings); continue; }
                var copy = settings.Clone();
                copy.DisplayDevice = device;
                var dock = new DockWindow(copy, false, device);
                _windows.Add(device,dock);
                dock.Show();
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Dock start failed", ex);
            Stop();
        }
    }

    public void Stop()
    {
        if (_settings != null) Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= DisplaysChanged;
        _settings = null;
        foreach (var dock in _windows.Values)
            try { dock.Close(); } catch (Exception ex) { AppLog.Warn("Dock stop: " + ex.Message); }
        _windows.Clear();
    }

    public Window? CreatePreviewWindow(DesktopSettings settings) =>
        new DockWindow(settings, preview: true) { WindowStartupLocation = WindowStartupLocation.CenterScreen };
}
