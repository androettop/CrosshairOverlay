using System;
using System.Diagnostics;
using System.Threading;

namespace CrosshairOverlay.Platform;

/// <summary>The mouse button a game uses to aim down sights.</summary>
public enum AimButton
{
    Right,
    Middle,
    Back,
    Forward,
}

[Flags]
public enum AimButtons
{
    None = 0,
    Right = 1,
    Middle = 2,
    Back = 4,
    Forward = 8,
}

/// <summary>How much of the user's mouse input the app can see, and so which games the feature covers.</summary>
public enum AimInputAccess
{
    /// <summary>Every press is seen, whichever window has focus. Nothing to manage.</summary>
    Full,

    /// <summary>Wayland: the mouse is read straight from the kernel, so every game is covered.</summary>
    FullDirect,

    /// <summary>
    /// Wayland without direct access: only presses XWayland sees, which is while an X11 window
    /// (most Proton/Wine games) has focus. Native Wayland games are not covered.
    /// </summary>
    XWaylandOnly,

    /// <summary>Wayland: the user is in the input group, but this session started before they were added.</summary>
    PendingRelogin,

    /// <summary>macOS: Input Monitoring has not been granted.</summary>
    NeedsPermission,

    /// <summary>Nothing can be read on this system.</summary>
    Unavailable,
}

public static class AimButtonExtensions
{
    public static AimButtons ToMask(this AimButton button) => button switch
    {
        AimButton.Middle => AimButtons.Middle,
        AimButton.Back => AimButtons.Back,
        AimButton.Forward => AimButtons.Forward,
        _ => AimButtons.Right,
    };

    public static AimButton Parse(string? value) =>
        Enum.TryParse<AimButton>(value, ignoreCase: true, out var button) ? button : AimButton.Right;
}

/// <summary>
/// Watches the global state of the mouse buttons used to aim, independently of which window has
/// focus. The state is polled on a background thread rather than hooked: polling needs no event
/// tap or hook to keep alive, never delays the game's own input, and every platform can answer
/// "is this button down right now" cheaply.
///
/// The thread only runs while someone needs it (the feature is on, or the settings window is open
/// to test it), so nothing reads the mouse when the feature is off.
/// </summary>
public abstract class AimInputMonitor : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(8);
    private static readonly TimeSpan AccessRefreshInterval = TimeSpan.FromSeconds(2);

    private readonly object _gate = new();
    private Thread? _thread;
    private ManualResetEventSlim? _stop;
    private int _buttons;
    private int _access;
    private int _refreshRequested;

    protected AimInputMonitor(AimInputAccess initialAccess)
    {
        _access = (int)initialAccess;
    }

    public static AimInputMonitor Create()
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsAimInputMonitor();
        }

        if (OperatingSystem.IsMacOS())
        {
            return new MacOsAimInputMonitor();
        }

        return new Linux.LinuxAimInputMonitor();
    }

    /// <summary>Buttons currently held down. Only meaningful while the monitor is active.</summary>
    public AimButtons Buttons => (AimButtons)Volatile.Read(ref _buttons);

    public AimInputAccess Access => (AimInputAccess)Volatile.Read(ref _access);

    /// <summary>True where access depends on the system or the user, so the settings window should explain it.</summary>
    public abstract bool ShowsAccessCard { get; }

    /// <summary>Raised on the polling thread whenever <see cref="Buttons"/> changes.</summary>
    public event EventHandler? ButtonsChanged;

    /// <summary>Raised on the polling thread whenever <see cref="Access"/> changes.</summary>
    public event EventHandler? AccessChanged;

    public bool IsActive
    {
        get
        {
            lock (_gate)
            {
                return _thread is not null;
            }
        }
    }

    public void SetActive(bool active)
    {
        Thread? toJoin = null;
        lock (_gate)
        {
            if (active && _thread is null)
            {
                _stop = new ManualResetEventSlim(false);
                _thread = new Thread(Run)
                {
                    IsBackground = true,
                    Name = "Aim input monitor",
                };
                _thread.Start(_stop);
            }
            else if (!active && _thread is not null)
            {
                _stop!.Set();
                toJoin = _thread;
                _thread = null;
                _stop = null;
            }
        }

        toJoin?.Join(TimeSpan.FromSeconds(1));
    }

    /// <summary>Re-checks access on the next tick, for when the user says they changed something.</summary>
    public void RefreshAccess()
    {
        Interlocked.Exchange(ref _refreshRequested, 1);
    }

    /// <summary>Asks the system for whatever access is missing, where the system offers a way to ask.</summary>
    public virtual void RequestAccess()
    {
        RefreshAccess();
    }

    public void Dispose()
    {
        SetActive(false);
        GC.SuppressFinalize(this);
    }

    /// <summary>Called on the polling thread before the first read.</summary>
    protected virtual void OnStart()
    {
    }

    /// <summary>Called on the polling thread after the last read.</summary>
    protected virtual void OnStop()
    {
    }

    /// <summary>Called on the polling thread when it starts and every couple of seconds after that.</summary>
    protected abstract AimInputAccess CheckAccess();

    /// <summary>Called on the polling thread every tick.</summary>
    protected abstract AimButtons ReadButtons();

    private void Run(object? state)
    {
        var stop = (ManualResetEventSlim)state!;
        try
        {
            OnStart();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Aim input monitor failed to start: {ex}");
        }

        var clock = Stopwatch.StartNew();
        var nextAccessCheck = TimeSpan.Zero;

        do
        {
            if (clock.Elapsed >= nextAccessCheck || Interlocked.Exchange(ref _refreshRequested, 0) == 1)
            {
                nextAccessCheck = clock.Elapsed + AccessRefreshInterval;
                SetAccess(SafeCheckAccess());
            }

            AimButtons buttons;
            try
            {
                buttons = ReadButtons();
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Aim input read failed: {ex.Message}");
                buttons = AimButtons.None;
            }

            SetButtons(buttons);
        }
        while (!stop.Wait(PollInterval));

        try
        {
            OnStop();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Aim input monitor failed to stop cleanly: {ex}");
        }

        // A button held when the monitor stops must not leave the overlay hidden.
        SetButtons(AimButtons.None);
    }

    private AimInputAccess SafeCheckAccess()
    {
        try
        {
            return CheckAccess();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Aim input access check failed: {ex.Message}");
            return AimInputAccess.Unavailable;
        }
    }

    private void SetButtons(AimButtons buttons)
    {
        if (Interlocked.Exchange(ref _buttons, (int)buttons) != (int)buttons)
        {
            ButtonsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void SetAccess(AimInputAccess access)
    {
        if (Interlocked.Exchange(ref _access, (int)access) != (int)access)
        {
            AccessChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
