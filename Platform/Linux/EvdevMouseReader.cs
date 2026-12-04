using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace CrosshairOverlay.Platform.Linux;

/// <summary>
/// Reads mouse buttons straight from the kernel's evdev devices (<c>/dev/input/event*</c>), below
/// Wayland, so presses are seen whichever window has focus. Those devices belong to the
/// <c>input</c> group, so this only works for users in it.
///
/// Rather than consuming the event stream (which would need a read loop per device), each tick
/// asks the kernel for the current key state with EVIOCGKEY. Devices are opened read-only and
/// never grabbed, so the game and the compositor keep receiving every event.
/// </summary>
internal sealed class EvdevMouseReader : IDisposable
{
    private const string InputDirectory = "/dev/input";

    private const int OReadOnly = 0x0;
    private const int ONonBlock = 0x800;
    private const int OCloseOnExec = 0x80000;

    private const int EvKey = 0x01;
    private const int KeyStateBytes = 0x300 / 8; // (KEY_MAX + 1) / 8

    private const int BtnLeft = 0x110;
    private const int BtnRight = 0x111;
    private const int BtnMiddle = 0x112;
    private const int BtnSide = 0x113;
    private const int BtnExtra = 0x114;
    private const int BtnForward = 0x115;
    private const int BtnBack = 0x116;

    private static readonly nuint EviocGKey = IoRead(0x18, KeyStateBytes);
    private static readonly nuint EviocGBitKey = IoRead(0x20 + EvKey, KeyStateBytes);

    private readonly Dictionary<string, int> _devices = [];
    private readonly byte[] _keyState = new byte[KeyStateBytes];

    public int DeviceCount => _devices.Count;

    /// <summary>Opens mice that appeared since the last scan and forgets the ones that went away.</summary>
    public void Rescan()
    {
        string[] paths;
        try
        {
            paths = Directory.GetFiles(InputDirectory, "event*");
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException or UnauthorizedAccessException or IOException)
        {
            paths = [];
        }

        foreach (var gone in _devices.Keys.Where(path => !paths.Contains(path)).ToList())
        {
            close(_devices[gone]);
            _devices.Remove(gone);
        }

        foreach (var path in paths)
        {
            if (_devices.ContainsKey(path))
            {
                continue;
            }

            var fd = open(path, OReadOnly | ONonBlock | OCloseOnExec);
            if (fd < 0)
            {
                continue;
            }

            if (IsMouse(fd))
            {
                _devices[path] = fd;
            }
            else
            {
                close(fd);
            }
        }
    }

    public AimButtons Read()
    {
        var buttons = AimButtons.None;
        List<string>? dead = null;

        foreach (var (path, fd) in _devices)
        {
            if (ioctl(fd, EviocGKey, _keyState) < 0)
            {
                (dead ??= []).Add(path);
                continue;
            }

            if (IsSet(_keyState, BtnRight)) buttons |= AimButtons.Right;
            if (IsSet(_keyState, BtnMiddle)) buttons |= AimButtons.Middle;
            if (IsSet(_keyState, BtnSide) || IsSet(_keyState, BtnBack)) buttons |= AimButtons.Back;
            if (IsSet(_keyState, BtnExtra) || IsSet(_keyState, BtnForward)) buttons |= AimButtons.Forward;
        }

        if (dead is not null)
        {
            foreach (var path in dead)
            {
                close(_devices[path]);
                _devices.Remove(path);
            }
        }

        return buttons;
    }

    /// <summary>
    /// True when <c>/etc/group</c> lists the user in the input group. If the devices still cannot be
    /// opened, the user was added after this session started and has to log in again.
    /// </summary>
    public static bool IsUserListedInInputGroup()
    {
        try
        {
            var user = Environment.UserName;
            foreach (var line in File.ReadLines("/etc/group"))
            {
                var fields = line.Split(':');
                if (fields.Length >= 4 && fields[0] == "input")
                {
                    return fields[3].Split(',').Contains(user, StringComparer.Ordinal);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return false;
    }

    public void Dispose()
    {
        foreach (var fd in _devices.Values)
        {
            close(fd);
        }

        _devices.Clear();
    }

    private static bool IsMouse(int fd)
    {
        var capabilities = new byte[KeyStateBytes];
        return ioctl(fd, EviocGBitKey, capabilities) >= 0
            && IsSet(capabilities, BtnLeft)
            && IsSet(capabilities, BtnRight);
    }

    private static bool IsSet(byte[] bits, int bit) => (bits[bit / 8] & (1 << (bit % 8))) != 0;

    // _IOC(_IOC_READ, 'E', nr, size) from <asm-generic/ioctl.h>.
    private static nuint IoRead(int number, int size) =>
        (nuint)((2u << 30) | ((uint)size << 16) | ((uint)'E' << 8) | (uint)number);

    [DllImport("libc", SetLastError = true)]
    private static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", SetLastError = true)]
    private static extern int close(int fd);

    [DllImport("libc", SetLastError = true)]
    private static extern int ioctl(int fd, nuint request, byte[] buffer);
}
