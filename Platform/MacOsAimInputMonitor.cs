using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CrosshairOverlay.Platform;

/// <summary>
/// Reads the mouse buttons from the HID system state. Since macOS 10.15, reading input meant for
/// other applications falls under the Input Monitoring privacy permission, so the monitor reports
/// whether it has been granted and can send the user to the right pane of System Settings.
/// </summary>
internal sealed class MacOsAimInputMonitor : AimInputMonitor
{
    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const int HidSystemState = 1; // kCGEventSourceStateHIDSystemState

    // CGMouseButton values.
    private const uint RightButton = 1;
    private const uint CenterButton = 2;
    private const uint BackButton = 3;
    private const uint ForwardButton = 4;

    private const string InputMonitoringSettingsUrl =
        "x-apple.systempreferences:com.apple.preference.security?Privacy_ListenEvent";

    public MacOsAimInputMonitor()
        : base(AimInputAccess.Full)
    {
    }

    public override bool ShowsAccessCard => true;

    public override void RequestAccess()
    {
        try
        {
            // Adds the app to the Input Monitoring list (or shows the system prompt the first time),
            // then opens the pane so the user can tick it without hunting for it.
            CGRequestListenEventAccess();
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
        }

        try
        {
            Process.Start(new ProcessStartInfo("open", InputMonitoringSettingsUrl) { UseShellExecute = false });
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Could not open Input Monitoring settings: {ex.Message}");
        }

        base.RequestAccess();
    }

    protected override AimInputAccess CheckAccess()
    {
        try
        {
            return CGPreflightListenEventAccess() ? AimInputAccess.Full : AimInputAccess.NeedsPermission;
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            // Before 10.15 there is no such permission.
            return AimInputAccess.Full;
        }
    }

    protected override AimButtons ReadButtons()
    {
        var buttons = AimButtons.None;
        if (CGEventSourceButtonState(HidSystemState, RightButton)) buttons |= AimButtons.Right;
        if (CGEventSourceButtonState(HidSystemState, CenterButton)) buttons |= AimButtons.Middle;
        if (CGEventSourceButtonState(HidSystemState, BackButton)) buttons |= AimButtons.Back;
        if (CGEventSourceButtonState(HidSystemState, ForwardButton)) buttons |= AimButtons.Forward;
        return buttons;
    }

    [DllImport(CoreGraphics)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool CGEventSourceButtonState(int stateId, uint button);

    [DllImport(CoreGraphics)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool CGPreflightListenEventAccess();

    [DllImport(CoreGraphics)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool CGRequestListenEventAccess();
}
