using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CrosshairOverlay.Platform.Linux;

/// <summary>
/// Reads the pointer's button state from the X server on a connection of its own, so it can be
/// polled from a background thread. On X11 that is the state of the real mouse whichever window
/// has focus. Under XWayland it is only what XWayland is told, which is while one of its windows
/// (an X11 game, for example) has the pointer.
///
/// XInput 2 is used when present because the core protocol only reports buttons 1 to 5, and the
/// side buttons are 8 and 9.
/// </summary>
internal sealed class X11PointerReader : IDisposable
{
    private const string LibX11 = "libX11.so.6";
    private const string LibXi = "libXi.so.6";

    private const int XIAllMasterDevices = 1;
    private const int XIMasterPointer = 1;

    // Core protocol button masks.
    private const uint Button2Mask = 1 << 9;
    private const uint Button3Mask = 1 << 10;

    private IntPtr _display;
    private readonly IntPtr _root;
    private readonly int _deviceId;
    private readonly bool _useXInput2;

    private X11PointerReader(IntPtr display, IntPtr root, int deviceId, bool useXInput2)
    {
        _display = display;
        _root = root;
        _deviceId = deviceId;
        _useXInput2 = useXInput2;
    }

    public static X11PointerReader? TryOpen()
    {
        IntPtr display;
        try
        {
            display = XOpenDisplay(IntPtr.Zero);
        }
        catch (DllNotFoundException)
        {
            return null;
        }

        if (display == IntPtr.Zero)
        {
            return null;
        }

        var root = XDefaultRootWindow(display);
        var deviceId = 0;
        var useXInput2 = false;
        try
        {
            // XI2 requests are only valid once the client has announced the version it speaks.
            int major = 2, minor = 0;
            if (XIQueryVersion(display, ref major, ref minor) == 0)
            {
                // XIGetClientPointer is no help here: it reports no device until a client pointer
                // has been assigned explicitly, which nobody does. The master pointer is what XI2
                // aggregates every physical mouse into.
                deviceId = FindMasterPointer(display);
                useXInput2 = deviceId > 0;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            useXInput2 = false;
        }

        Trace.WriteLine(useXInput2
            ? $"Aim input: reading X11 pointer through XInput 2 (device {deviceId})."
            : "Aim input: XInput 2 unavailable; side buttons cannot be read on this X server.");

        return new X11PointerReader(display, root, deviceId, useXInput2);
    }

    private static int FindMasterPointer(IntPtr display)
    {
        var devices = XIQueryDevice(display, XIAllMasterDevices, out var count);
        if (devices == IntPtr.Zero)
        {
            return 0;
        }

        try
        {
            var size = Marshal.SizeOf<XIDeviceInfo>();
            for (var i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<XIDeviceInfo>(devices + i * size);
                if (info.Use == XIMasterPointer)
                {
                    return info.DeviceId;
                }
            }

            return 0;
        }
        finally
        {
            XIFreeDeviceInfo(devices);
        }
    }

    public AimButtons Read()
    {
        if (_display == IntPtr.Zero)
        {
            return AimButtons.None;
        }

        return _useXInput2 ? ReadXInput2() : ReadCore();
    }

    private AimButtons ReadXInput2()
    {
        XIQueryPointer(_display, _deviceId, _root, out _, out _, out _, out _, out _, out _,
            out var buttonState, out _, out _);

        if (buttonState.Mask == IntPtr.Zero)
        {
            return AimButtons.None;
        }

        try
        {
            var mask = new byte[Math.Max(0, buttonState.MaskLength)];
            Marshal.Copy(buttonState.Mask, mask, 0, mask.Length);

            var buttons = AimButtons.None;
            if (IsSet(mask, 2)) buttons |= AimButtons.Middle;
            if (IsSet(mask, 3)) buttons |= AimButtons.Right;
            if (IsSet(mask, 8)) buttons |= AimButtons.Back;
            if (IsSet(mask, 9)) buttons |= AimButtons.Forward;
            return buttons;
        }
        finally
        {
            XFree(buttonState.Mask);
        }
    }

    private AimButtons ReadCore()
    {
        XQueryPointer(_display, _root, out _, out _, out _, out _, out _, out _, out var mask);

        var buttons = AimButtons.None;
        if ((mask & Button2Mask) != 0) buttons |= AimButtons.Middle;
        if ((mask & Button3Mask) != 0) buttons |= AimButtons.Right;
        return buttons;
    }

    private static bool IsSet(byte[] mask, int bit)
    {
        var index = bit / 8;
        return index < mask.Length && (mask[index] & (1 << (bit % 8))) != 0;
    }

    public void Dispose()
    {
        if (_display != IntPtr.Zero)
        {
            XCloseDisplay(_display);
            _display = IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XIButtonState
    {
        public int MaskLength;
        public IntPtr Mask;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XIDeviceInfo
    {
        public int DeviceId;
        public IntPtr Name;
        public int Use;
        public int Attachment;
        public int Enabled;
        public int ClassCount;
        public IntPtr Classes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XIModifierState
    {
        public int Base;
        public int Latched;
        public int Locked;
        public int Effective;
    }

    [DllImport(LibX11)]
    private static extern IntPtr XOpenDisplay(IntPtr displayName);

    [DllImport(LibX11)]
    private static extern int XCloseDisplay(IntPtr display);

    [DllImport(LibX11)]
    private static extern IntPtr XDefaultRootWindow(IntPtr display);

    [DllImport(LibX11)]
    private static extern int XFree(IntPtr data);

    [DllImport(LibX11)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool XQueryPointer(IntPtr display, IntPtr window, out IntPtr root, out IntPtr child,
        out int rootX, out int rootY, out int windowX, out int windowY, out uint mask);

    [DllImport(LibXi)]
    private static extern int XIQueryVersion(IntPtr display, ref int major, ref int minor);

    [DllImport(LibXi)]
    private static extern IntPtr XIQueryDevice(IntPtr display, int deviceId, out int count);

    [DllImport(LibXi)]
    private static extern void XIFreeDeviceInfo(IntPtr info);

    [DllImport(LibXi)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool XIQueryPointer(IntPtr display, int deviceId, IntPtr window, out IntPtr root,
        out IntPtr child, out double rootX, out double rootY, out double windowX, out double windowY,
        out XIButtonState buttons, out XIModifierState modifiers, out XIModifierState group);
}
