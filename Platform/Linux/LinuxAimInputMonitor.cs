using System;

namespace CrosshairOverlay.Platform.Linux;

/// <summary>
/// On X11 the X server reports the real mouse to anyone who asks, so that is all it takes.
///
/// On Wayland the app runs on XWayland, which only learns about the mouse while one of its windows
/// has the pointer. That still covers games that run through XWayland (most Proton/Wine games), and
/// costs nothing. To cover native Wayland games too, the mouse is read from the kernel's evdev
/// devices, which needs the user to be in the input group; both sources are combined.
/// </summary>
internal sealed class LinuxAimInputMonitor : AimInputMonitor
{
    private readonly bool _isWayland;
    private X11PointerReader? _x11;
    private EvdevMouseReader? _evdev;

    public LinuxAimInputMonitor()
        : base(DetectWayland() ? AimInputAccess.XWaylandOnly : AimInputAccess.Full)
    {
        _isWayland = DetectWayland();
    }

    public override bool ShowsAccessCard => _isWayland;

    protected override void OnStart()
    {
        _x11 = X11PointerReader.TryOpen();
        if (_isWayland)
        {
            _evdev = new EvdevMouseReader();
        }
    }

    protected override void OnStop()
    {
        _x11?.Dispose();
        _x11 = null;
        _evdev?.Dispose();
        _evdev = null;
    }

    protected override AimInputAccess CheckAccess()
    {
        if (!_isWayland)
        {
            return _x11 is not null ? AimInputAccess.Full : AimInputAccess.Unavailable;
        }

        _evdev?.Rescan();
        if (_evdev is { DeviceCount: > 0 })
        {
            return AimInputAccess.FullDirect;
        }

        if (EvdevMouseReader.IsUserListedInInputGroup())
        {
            return AimInputAccess.PendingRelogin;
        }

        return _x11 is not null ? AimInputAccess.XWaylandOnly : AimInputAccess.Unavailable;
    }

    protected override AimButtons ReadButtons()
    {
        var buttons = AimButtons.None;
        if (_evdev is { DeviceCount: > 0 })
        {
            buttons |= _evdev.Read();
        }

        if (_x11 is not null)
        {
            buttons |= _x11.Read();
        }

        return buttons;
    }

    private static bool DetectWayland() =>
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"))
        || string.Equals(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "wayland",
            StringComparison.OrdinalIgnoreCase);
}
