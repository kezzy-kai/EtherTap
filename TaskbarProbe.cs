using System.Runtime.InteropServices;
using System.Windows.Automation;
using static TapBar.NativeMethods;

namespace TapBar;

internal static class TaskbarProbe
{
    private static readonly HashSet<string> ChevronNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Show hidden icons",
        "Show hidden system tray icons",
        "显示隐藏的图标",
        "显示隐藏图标",
        "显示隐藏的通知图标",
        "顯示隱藏的圖示",
        "顯示隱藏圖示"
    };

    internal static nint FindTaskbar() => FindWindow("Shell_TrayWnd", null);

    internal static TaskbarArea? ReadArea(nint taskbar)
    {
        if (taskbar == 0 || !IsWindowVisible(taskbar) || !GetWindowRect(taskbar, out var bounds))
            return null;

        var monitor = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        var handle = MonitorFromWindow(taskbar, MonitorDefaultToNearest);
        var dpi = GetDpiForWindow(taskbar);
        if (dpi == 0 || !GetMonitorInfo(handle, ref monitor))
            return null;

        var tray = FindWindowEx(taskbar, 0, "TrayNotifyWnd", null);
        if (tray == 0 || !GetWindowRect(tray, out var trayBounds) || trayBounds.IsEmpty || !bounds.Contains(trayBounds))
            return new TaskbarArea(taskbar, bounds, monitor.Monitor, dpi, IsTaskbarAutoHidden(), 0, default);
        return new TaskbarArea(taskbar, bounds, monitor.Monitor, dpi, IsTaskbarAutoHidden(), tray, trayBounds);
    }

    internal static ProbeResult Locate(TaskbarArea area, int iconSize, nint confirmedTray, int slots)
    {
        if (!area.CanDisplay)
            return new("Taskbar is hidden, moving, or vertical.");

        try
        {
            var taskbar = AutomationElement.FromHandle(area.Handle);
            var request = new CacheRequest
            {
                AutomationElementMode = AutomationElementMode.None,
                TreeScope = TreeScope.Element,
                TreeFilter = Automation.RawViewCondition
            };
            request.Add(AutomationElement.AutomationIdProperty);
            request.Add(AutomationElement.ProcessIdProperty);
            request.Add(AutomationElement.NameProperty);
            request.Add(AutomationElement.ControlTypeProperty);
            request.Add(AutomationElement.BoundingRectangleProperty);
            request.Add(AutomationElement.IsOffscreenProperty);
            request.Add(AutomationElement.IsKeyboardFocusableProperty);
            request.Add(AutomationElement.IsInvokePatternAvailableProperty);

            TrayElement[] elements;
            using (request.Activate())
            {
                elements = taskbar.FindAll(TreeScope.Descendants, Condition.TrueCondition)
                    .Cast<AutomationElement>()
                    .Where(element => element.Cached.ProcessId != Environment.ProcessId)
                    .Select(ReadElement)
                    .Where(element => !element.Offscreen && !element.Bounds.IsEmpty)
                    .ToArray();
            }

            return Resolve(area, iconSize, confirmedTray, slots, elements);
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException
            or ArgumentException or TimeoutException)
        {
            return new($"Explorer accessibility query unavailable ({exception.GetType().Name}): {exception.Message}");
        }
    }

    internal static ProbeResult Resolve(TaskbarArea area, int iconSize, nint confirmedTray, int slots, TrayElement[] elements)
    {
        var buttons = elements.Where(element => element.ControlType == ControlType.Button
            && area.VisibleBounds.Contains(element.Bounds)
            && element.Bounds.Width <= area.Scale(80)).ToArray();
        var chevrons = buttons.Where(button => IsChevron(button, elements)).ToArray();
        if (chevrons.Length > 1)
            return new("Ambiguous overflow button.");

        // Explorer scales the button during flyout transitions and can temporarily drop
        // its accessible name. Only trust the native edge once it matches this chevron.
        var edge = area.TrayBounds.Left;
        var calibrated = area.Tray != 0 && area.Tray == confirmedTray;
        var arrow = chevrons.SingleOrDefault();
        if (chevrons.Length == 0)
        {
            if (!calibrated)
                return new("Overflow button unavailable.");
            arrow = buttons.FirstOrDefault(b => b.Id == "SystemTrayIcon" && b.Bounds.Left <= edge + 1
                && b.Bounds.Right > edge);
            if (arrow.Bounds.IsEmpty && buttons.Any(b => b.Bounds.Contains(edge + 1, area.TrayBounds.Top + area.TrayBounds.Height / 2)))
                return new("Overflow button removed.", Blocked: true);
        }

        var bounds = arrow.Bounds;
        var aligned = area.Tray != 0 && Math.Abs(bounds.Left - edge) <= 1;
        var useTray = aligned || (calibrated && (bounds.IsEmpty || Math.Abs(bounds.Left - edge) <= area.Scale(16)));
        var anchor = useTray ? area.TrayBounds : bounds;
        var placement = area.PlaceLeftOf(anchor, iconSize, slots);
        if (!area.VisibleBounds.Contains(placement) || placement.Height < area.Scale(22))
            return new("Insufficient visible space.", bounds, Blocked: true);

        int safeLeft = area.VisibleBounds.Left;
        foreach (var element in elements)
        {
            if (!element.IsInteractive || element == arrow || element.Bounds.Left >= anchor.Left
                || element.Bounds.Bottom <= placement.Top || element.Bounds.Top >= placement.Bottom)
                continue;
            safeLeft = Math.Max(safeLeft, element.Bounds.Right);
        }
        if (safeLeft > placement.Left)
            return new("Space occupied by a taskbar control.", bounds, Blocked: true);

        return new("Located", bounds, placement, useTray ? area.Tray : 0, safeLeft);
    }

    private static bool IsChevron(TrayElement button, TrayElement[] elements) =>
        ChevronNames.Contains(button.Name)
        || button.Id is "SystemTray.OverflowButton" or "SystemTray.OverflowChevron"
        || (button.Id == "SystemTrayIcon" && elements.Any(element =>
            element.Name == "\uE971" && button.Bounds.Contains(element.Bounds)));

    private static TrayElement ReadElement(AutomationElement element)
    {
        var cached = element.Cached;
        var bounds = cached.BoundingRectangle;
        var rect = default(PixelRect);
        if (!bounds.IsEmpty && double.IsFinite(bounds.X) && double.IsFinite(bounds.Y)
            && double.IsFinite(bounds.Right) && double.IsFinite(bounds.Bottom))
        {
            rect = new PixelRect((int)Math.Floor(bounds.Left), (int)Math.Floor(bounds.Top),
                (int)Math.Ceiling(bounds.Right), (int)Math.Ceiling(bounds.Bottom));
        }

        var interactive = cached.IsKeyboardFocusable
            || element.GetCachedPropertyValue(AutomationElement.IsInvokePatternAvailableProperty) is true
            || cached.ControlType == ControlType.Button
            || cached.ControlType == ControlType.SplitButton
            || cached.ControlType == ControlType.MenuItem
            || cached.ControlType == ControlType.Edit
            || cached.ControlType == ControlType.ListItem
            || cached.ControlType == ControlType.CheckBox;

        return new TrayElement(cached.AutomationId, cached.Name, cached.ControlType,
            rect, cached.IsOffscreen, interactive);
    }

    internal readonly record struct TrayElement(string Id, string Name, ControlType ControlType,
        PixelRect Bounds, bool Offscreen, bool IsInteractive);
}

internal readonly record struct TaskbarArea(nint Handle, PixelRect Bounds, PixelRect Monitor,
    uint Dpi, bool AutoHide, nint Tray, PixelRect TrayBounds)
{
    internal PixelRect VisibleBounds => Bounds.Intersect(Monitor);
    internal bool CanDisplay => Bounds.Width > Bounds.Height && Bounds.Height > 0
        && VisibleBounds.Height >= Bounds.Height - Scale(AutoHide ? 2 : 4);

    internal int Scale(int dips) => (int)Math.Round(dips * Dpi / 96.0);

    internal PixelRect PlaceLeftOf(PixelRect anchor, int iconSize, int slots)
    {
        var size = Math.Min(Scale(iconSize + 8), VisibleBounds.Height - Scale(4));
        var right = anchor.Left - Scale(3);
        var top = anchor.Top + (anchor.Height - size) / 2;
        return new PixelRect(right - size * slots, top, right, top + size);
    }
}

internal readonly record struct ProbeResult(string Status, PixelRect? Chevron = null,
    PixelRect? Placement = null, nint ConfirmedTray = 0, int SafeLeft = 0, bool Blocked = false);
