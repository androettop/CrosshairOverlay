using System.Runtime.InteropServices;

namespace CrosshairOverlay.Platform;

/// <summary>
/// Windows reports the physical state of every mouse button to any process through
/// GetAsyncKeyState, whichever window has focus, so there is nothing to ask for.
/// </summary>
internal sealed class WindowsAimInputMonitor : AimInputMonitor
{
    private const int VkRButton = 0x02;
    private const int VkMButton = 0x04;
    private const int VkXButton1 = 0x05;
    private const int VkXButton2 = 0x06;

    public WindowsAimInputMonitor()
        : base(AimInputAccess.Full)
    {
    }

    public override bool ShowsAccessCard => false;

    protected override AimInputAccess CheckAccess() => AimInputAccess.Full;

    protected override AimButtons ReadButtons()
    {
        var buttons = AimButtons.None;
        if (IsDown(VkRButton)) buttons |= AimButtons.Right;
        if (IsDown(VkMButton)) buttons |= AimButtons.Middle;
        if (IsDown(VkXButton1)) buttons |= AimButtons.Back;
        if (IsDown(VkXButton2)) buttons |= AimButtons.Forward;
        return buttons;
    }

    private static bool IsDown(int virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);
}
