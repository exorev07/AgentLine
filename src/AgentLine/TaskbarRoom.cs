using System.Windows;
using System.Windows.Automation;

namespace AgentLine;

/// <summary>
/// Finds where the taskbar's own buttons (Start, Task View, Widgets, the app buttons) end, so the
/// box can stay clear of them: the taskbar doesn't know the box is there and won't make room.
///
/// Uses UI Automation, Windows' accessibility interface (what screen readers use): the taskbar
/// lists its buttons there with their positions. It reads positions only. The check runs every
/// couple of seconds on a background thread, never on the UI thread: the box is a child of the
/// taskbar and shares its input queue, so waiting on Explorer there could freeze both.
/// </summary>
public sealed class TaskbarRoom : IDisposable
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The free stretch for the box, in screen pixels along the taskbar: from where the app
    /// buttons end (<see cref="ButtonsEnd"/>) up to <see cref="Before"/>, the start of the
    /// Widgets button when it sits between them and the tray, or null when the tray is next.
    /// On another screen's taskbar (no tray window to go by), Before is where its clock starts.
    /// </summary>
    public sealed record Space(int ButtonsEnd, int? Before);

    // One measurement: for which taskbar, and the free stretch on it.
    private sealed record Result(IntPtr Taskbar, bool Vertical, Space Space);

    private readonly IntPtr _taskbar;   // the taskbar this widget sits on
    private readonly Timer _timer;
    private volatile Result? _latest;   // written by the background thread, read by the UI thread
    private AutomationElement? _frame;   // the taskbar's button container, found once and reused
    private IntPtr _frameTaskbar;
    private bool _disposed;
    private volatile bool _active = true;   // see Active
    private int _checking;                  // 1 while a check runs (Interlocked), so two never overlap
    private volatile bool _checkAgain;      // a check was asked for while one ran: run it when that ends

    /// <summary>
    /// Raised, on a background thread, when a check finds the free stretch has changed. The box
    /// then re-places itself at once instead of at its next one-second tick.
    /// </summary>
    public event Action? Changed;

    /// <summary>
    /// Whether the box needs the measurement. Set false while the box is hidden (no session
    /// open, or hidden from the menu): the check asks Explorer through UI Automation, and
    /// there's no point doing that every two seconds for a box nobody sees. The last result is
    /// kept meanwhile; set true again, it checks at once and raises Changed if things moved.
    /// </summary>
    public bool Active
    {
        get => _active;
        set
        {
            if (_active == value)
                return;
            _active = value;
            if (value)
            {
                lock (_timer)
                {
                    if (!_disposed)
                        _timer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);
                }
            }
        }
    }

    public TaskbarRoom(IntPtr taskbar)
    {
        _taskbar = taskbar;
        // A one-shot timer, re-armed after each check, so two checks never overlap.
        // A check takes about 20 ms, so running it all the time costs next to nothing.
        // Started only once _timer is set: Check locks on it, and a timer started at once can
        // fire on the thread pool before the assignment above has happened.
        _timer = new Timer(_ => Check(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _timer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// The free stretch before the tray (see <see cref="Space"/>): right edges on a horizontal
    /// taskbar, bottom edges on a vertical one. Null if not known (yet), and then the box
    /// assumes it has room.
    /// </summary>
    public Space? FreeSpace(Taskbar.Info tb)
    {
        Result? r = _latest;
        return r != null && r.Taskbar == tb.Handle && r.Vertical == tb.IsVertical ? r.Space : null;
    }

    private void Check()
    {
        // Active can re-arm the timer while a check is still running: let the later one go,
        // but tell the running check to start the next one at once instead of in two seconds.
        if (Interlocked.Exchange(ref _checking, 1) == 1)
        {
            _checkAgain = true;
            return;
        }
        bool skipped = false;
        try
        {
            if (!_active)
            {
                skipped = true;
                return;   // the box is hidden: keep the last result, check again once it shows
            }

            Result? before = _latest;
            try
            {
                _latest = Measure();
            }
            catch (Exception)
            {
                // Explorer restarting, a button vanishing mid-read, UI Automation timing out:
                // forget the container and find it again next time.
                _latest = null;
                _frame = null;
            }
            if (!Equals(before, _latest))   // records compare by value
                Changed?.Invoke();
        }
        finally
        {
            Interlocked.Exchange(ref _checking, 0);
            lock (_timer)
            {
                // While hidden the timer still ticks, but each tick returns at once (above).
                // At once instead when a check was asked for meanwhile, or when the box showed
                // again after this tick skipped (Active's own re-arm may have come just before
                // this one and been overwritten).
                bool now = _checkAgain || (skipped && _active);
                _checkAgain = false;
                if (!_disposed)
                    _timer.Change(now ? TimeSpan.Zero : Every, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private Result? Measure()
    {
        if (Taskbar.FindByHandle(_taskbar) is not Taskbar.Info tb)
            return null;

        // "TaskbarFrame" holds the taskbar's buttons, the tray's included.
        if (_frame == null || _frameTaskbar != tb.Handle)
        {
            _frame = AutomationElement.FromHandle(tb.Handle).FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "TaskbarFrame"));
            _frameTaskbar = tb.Handle;
            if (_frame == null)
                return null;
        }

        // Ask for every button's class and position in one go (a cache request), instead of
        // one call into Explorer per value.
        var request = new CacheRequest();
        request.Add(AutomationElement.ClassNameProperty);
        request.Add(AutomationElement.AutomationIdProperty);
        request.Add(AutomationElement.BoundingRectangleProperty);
        AutomationElementCollection buttons;
        using (request.Activate())
            buttons = _frame.FindAll(TreeScope.Children, System.Windows.Automation.Condition.TrueCondition);

        // Where the tray starts: on the main taskbar its window says so (Taskbar.Find); on another
        // screen's taskbar, the first of the "SystemTray.*" buttons (there just the clock).
        // Positions are in screen pixels, as this app is DPI aware.
        int trayStart = tb.IsVertical ? tb.Tray.Top : tb.Tray.Left;
        if (!tb.IsMain)
        {
            trayStart = tb.IsVertical ? tb.Bounds.Bottom : tb.Bounds.Right;
            foreach (AutomationElement button in buttons)
            {
                if (IsTrayButton(button) && Extent(button, tb) is (double start, _))
                    trayStart = Math.Min(trayStart, (int)Math.Floor(start));
            }
        }

        // The furthest edge of any button that starts before the tray. The tray's own icons
        // don't count.
        int end = tb.IsVertical ? tb.Bounds.Top : tb.Bounds.Left;
        (int Start, int Stop)? widgets = null;
        foreach (AutomationElement button in buttons)
        {
            if (IsTrayButton(button) || Extent(button, tb) is not (double start, double stop))
                continue;
            if (start >= trayStart)
                continue;
            if ((string)button.GetCachedPropertyValue(AutomationElement.AutomationIdProperty) == "WidgetsButton")
                widgets = ((int)Math.Floor(start), (int)Math.Ceiling(stop));
            else
                end = Math.Max(end, (int)Math.Ceiling(stop));
        }

        // The Widgets button (the weather) sits at the far end of the taskbar, next to the tray,
        // when the app buttons are left-aligned. Then the box goes between the app buttons and
        // it, rather than being squeezed out by it. Anywhere else it counts as a button.
        if (widgets is (int wStart, int wStop))
        {
            if (wStart >= end)
                return new Result(tb.Handle, tb.IsVertical, new Space(end, wStart));
            end = Math.Max(end, wStop);
        }
        return new Result(tb.Handle, tb.IsVertical, new Space(end, tb.IsMain ? null : trayStart));
    }

    private static bool IsTrayButton(AutomationElement button) =>
        ((string)button.GetCachedPropertyValue(AutomationElement.ClassNameProperty)).StartsWith("SystemTray.");

    // A button's start and end along the taskbar, or null for a hidden one (no size).
    private static (double Start, double Stop)? Extent(AutomationElement button, Taskbar.Info tb)
    {
        var r = (Rect)button.GetCachedPropertyValue(AutomationElement.BoundingRectangleProperty);
        if (r.IsEmpty || r.Width <= 0 || r.Height <= 0)
            return null;
        return tb.IsVertical ? (r.Top, r.Bottom) : (r.Left, r.Right);
    }

    public void Dispose()
    {
        lock (_timer)
        {
            _disposed = true;
            _timer.Dispose();
        }
    }
}
