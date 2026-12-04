using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using CrosshairOverlay.Platform;
using CrosshairOverlay.Platform.Linux;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace CrosshairOverlay;

public partial class App : Application
{
    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private OverlaySettingsStore? _settingsStore;
    private readonly WindowsDisplayService _displayService = new();

    // Only Wayland gates screen capture behind a permission prompt; null elsewhere.
    private readonly WaylandScreenCaptureService? _captureService;
    private readonly IWindowsOverlayPlatformService _platformService;
    private readonly List<MainWindow> _overlayWindows = [];
    private readonly AimInputMonitor _aimInput = AimInputMonitor.Create();
    private string _aimConfigKey = string.Empty;
    private bool _aimButtonWasDown;
    private bool _aimHidden;
    private ConfigWindow? _configWindow;
    private string _lastMonitorSelectionKey = string.Empty;
    private bool _motionCaptureRequested;
    private NativeMenuItem? _openSettingsItem;
    private NativeMenuItem? _exitItem;
    private TrayIcon? _trayIcon;

    public App()
    {
        if (OperatingSystem.IsMacOS())
        {
            _platformService = new MacOsOverlayPlatformService();
        }
        else if (OperatingSystem.IsLinux())
        {
            _captureService = new WaylandScreenCaptureService(() => _displayService.GetLinuxMonitors());
            _platformService = new LinuxOverlayPlatformService(_captureService);
        }
        else
        {
            _platformService = new WindowsOverlayPlatformService();
        }
    }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _desktop = desktop;
            _desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            var settingsService = new SettingsService();
            _settingsStore = new OverlaySettingsStore(settingsService);
            _settingsStore.SettingsChanged += OnSettingsChanged;

            _desktop.ShutdownRequested += (_, _) =>
            {
                _captureService?.Dispose();
                _aimInput.Dispose();
            };

            _aimInput.ButtonsChanged += (_, _) => Dispatcher.UIThread.Post(ApplyAimButtons);

            CreateTrayIcon();
            RebuildOverlayWindows(_settingsStore.Current);
            SyncScreenCapture(_settingsStore.Current);
            SyncAimInput(_settingsStore.Current);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void CreateTrayIcon()
    {
        if (_settingsStore is null)
        {
            return;
        }

        _openSettingsItem = new NativeMenuItem("Ajustes");
        _openSettingsItem.Click += (_, _) => OpenOrFocusConfigWindow();

        _exitItem = new NativeMenuItem("Exit");
        _exitItem.Click += (_, _) => _desktop?.Shutdown();

        var menu = new NativeMenu
        {
            _openSettingsItem,
            new NativeMenuItemSeparator(),
            _exitItem
        };

        _trayIcon = new TrayIcon
        {
            ToolTipText = "Crosshair Overlay",
            Menu = menu,
            IsVisible = true
        };

        var icon = TryCreateTrayIcon();
        if (icon is not null)
        {
            _trayIcon.Icon = icon;
        }

        _trayIcon.Clicked += (_, _) => OpenOrFocusConfigWindow();

        var icons = new TrayIcons
        {
            _trayIcon
        };

        TrayIcon.SetIcons(this, icons);
        UpdateTrayLocalization(_settingsStore.Current.Language);
    }

    private void AppMenuSettings_OnClick(object? sender, EventArgs e)
    {
        OpenOrFocusConfigWindow();
    }

    private void AppMenuExit_OnClick(object? sender, EventArgs e)
    {
        _desktop?.Shutdown();
    }

    private void OpenOrFocusConfigWindow()
    {
        if (_settingsStore is null)
        {
            return;
        }

        if (_configWindow is not null)
        {
            FocusConfigWindow(_configWindow);
            return;
        }

        _configWindow = new ConfigWindow(_settingsStore, _displayService.GetMonitorBounds(), _captureService, _aimInput);
        _configWindow.Opened += OnConfigWindowOpened;
        _configWindow.Closed += (_, _) =>
        {
            _configWindow = null;
            SyncAimInput(_settingsStore.Current);
        };

        // The settings window reads the mouse too, to let the user test the aim button.
        SyncAimInput(_settingsStore.Current);
        FocusConfigWindow(_configWindow);
    }

    private void OnConfigWindowOpened(object? sender, EventArgs e)
    {
        if (sender is ConfigWindow window && _settingsStore is not null)
        {
            _platformService.SetExcludeFromCapture(window, !_settingsStore.Current.DebugAllowConfigWindowCapture);
        }
    }

    private static void FocusConfigWindow(ConfigWindow window)
    {
        if (!window.IsVisible)
        {
            window.Show();
        }

        window.WindowState = WindowState.Normal;
        window.Activate();
    }

    private void OnSettingsChanged(object? sender, OverlaySettings settings)
    {
        UpdateTrayLocalization(settings.Language);
        SyncScreenCapture(settings);
        SyncAimInput(settings);

        if (_configWindow is not null)
        {
            _platformService.SetExcludeFromCapture(_configWindow, !settings.DebugAllowConfigWindowCapture);
        }

        var selectionKey = BuildMonitorSelectionKey(settings.EnabledMonitorIndices);
        if (!string.Equals(selectionKey, _lastMonitorSelectionKey, StringComparison.Ordinal))
        {
            RebuildOverlayWindows(settings);
        }
    }

    /// <summary>
    /// Keeps the capture session tied to the motion detection toggle: turning motion detection on
    /// asks the compositor for permission, turning it off closes the session. Toggling it therefore
    /// always produces a fresh permission prompt.
    /// </summary>
    private void SyncScreenCapture(OverlaySettings settings)
    {
        if (_captureService is null)
        {
            return;
        }

        _captureService.TargetFramesPerSecond = settings.MotionCaptureFps;

        if (settings.EnableMotionDetection == _motionCaptureRequested)
        {
            return;
        }

        _motionCaptureRequested = settings.EnableMotionDetection;
        if (_motionCaptureRequested)
        {
            _captureService.RequestAccess();
        }
        else
        {
            _captureService.Stop();
        }
    }

    /// <summary>
    /// Only reads the mouse while something needs it: the feature itself, or the settings window,
    /// which shows whether the button is detected. Changing the feature's settings starts over from
    /// a visible overlay, so a toggle never stays stuck on hidden.
    /// </summary>
    private void SyncAimInput(OverlaySettings settings)
    {
        _aimInput.SetActive(settings.HideWhileAiming || _configWindow is not null);

        var key = $"{settings.HideWhileAiming}|{settings.AimButton}|{settings.AimMode}";
        if (!string.Equals(key, _aimConfigKey, StringComparison.Ordinal))
        {
            _aimConfigKey = key;
            _aimButtonWasDown = IsAimButtonDown(settings);
            SetAimHidden(settings.HideWhileAiming
                && string.Equals(settings.AimMode, "Hold", StringComparison.Ordinal)
                && _aimButtonWasDown);
        }
    }

    private void ApplyAimButtons()
    {
        if (_settingsStore is null)
        {
            return;
        }

        var settings = _settingsStore.Current;
        var isDown = IsAimButtonDown(settings);
        var wasDown = _aimButtonWasDown;
        _aimButtonWasDown = isDown;

        if (!settings.HideWhileAiming)
        {
            SetAimHidden(false);
        }
        else if (string.Equals(settings.AimMode, "Toggle", StringComparison.Ordinal))
        {
            if (isDown && !wasDown)
            {
                SetAimHidden(!_aimHidden);
            }
        }
        else
        {
            SetAimHidden(isDown);
        }
    }

    private bool IsAimButtonDown(OverlaySettings settings) =>
        (_aimInput.Buttons & AimButtonExtensions.Parse(settings.AimButton).ToMask()) != 0;

    private void SetAimHidden(bool hidden)
    {
        if (_aimHidden == hidden)
        {
            return;
        }

        _aimHidden = hidden;
        foreach (var window in _overlayWindows)
        {
            window.SetAimHidden(hidden);
        }
    }

    private void RebuildOverlayWindows(OverlaySettings settings)
    {
        if (_desktop is null || _settingsStore is null)
        {
            return;
        }

        foreach (var window in _overlayWindows)
        {
            window.Close();
        }

        _overlayWindows.Clear();

        var monitorBounds = _displayService.GetMonitorBounds();
        var selectedIndices = (settings.EnabledMonitorIndices ?? [])
            .Distinct()
            .Where(index => index >= 0 && index < monitorBounds.Count)
            .ToList();

        foreach (var index in selectedIndices)
        {
            var window = new MainWindow(_settingsStore, _platformService, monitorBounds[index]);
            window.SetAimHidden(_aimHidden);
            _overlayWindows.Add(window);
            window.Show();
        }

        _desktop.MainWindow = _overlayWindows.Count > 0 ? _overlayWindows[0] : null;
        _lastMonitorSelectionKey = BuildMonitorSelectionKey(settings.EnabledMonitorIndices);
    }

    private void UpdateTrayLocalization(string language)
    {
        var isSpanish = string.Equals(language, "es", StringComparison.OrdinalIgnoreCase);
        if (_openSettingsItem is not null)
        {
            _openSettingsItem.Header = isSpanish ? "Ajustes" : "Settings";
        }

        if (_exitItem is not null)
        {
            _exitItem.Header = isSpanish ? "Salir" : "Exit";
        }

        if (_trayIcon is not null)
        {
            _trayIcon.ToolTipText = isSpanish ? "Overlay de mira" : "Crosshair Overlay";
        }
    }

    private static string BuildMonitorSelectionKey(IReadOnlyList<int>? selected)
    {
        if (selected is null || selected.Count == 0)
        {
            return string.Empty;
        }

        return string.Join(",", selected.OrderBy(x => x));
    }

    internal static WindowIcon? TryCreateTrayIcon()
    {
        try
        {
            var iconPath = Path.Combine(AppContext.BaseDirectory, "tray.ico");
            if (!File.Exists(iconPath))
            {
                Trace.WriteLine($"Tray icon file not found: {iconPath}");
                return null;
            }

            using var stream = File.OpenRead(iconPath);
            return new WindowIcon(stream);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Tray icon load failed: {ex}");
            return null;
        }
    }
}