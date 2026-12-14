using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using static TapBar.NativeMethods;

namespace TapBar;

internal sealed class TaskbarOverlay : IDisposable
{
    internal const string WindowTitle = "TapBar · Taskbar";
    internal static readonly uint RestoreMessage = RegisterWindowMessage("TapBar.Restore");
    private bool rebuild;
    private static readonly SemaphoreSlim probeSlots = new(2);

    private readonly HwndSource host;
    private HwndSource window;
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer debounce;
    private readonly DispatcherTimer reconciliation;
    private readonly DispatcherTimer pressWatch;
    private readonly uint taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private readonly WinEventProc taskbarEvent;
    private readonly List<nint> hooks = [];
    private readonly EthernetIcon icon;
    private readonly UniformGrid strip = new() { Rows = 1 };
    private readonly ScreenIcon screen = new();
    private readonly ScreenTap screenTap;
    private bool ShowEthernet => settings.EthernetEnabled && !HiddenBySetting;
    private int Slots => (settings.ScreenEnabled ? 1 : 0) + (ShowEthernet ? 1 : 0);
    private bool? pressedScreen;
    internal string ShortcutStatus => screenTap.ShortcutStatus;

    private void ConfigureTools()
    {
        CancelPointer();
        screenTap.Configure(settings.ScreenEnabled, settings.UseHotkey, settings.MoveWake, settings.WakeDelayMs);
        screen.Hint(screenTap.ShortcutStatus);
        UpdateStrip();
    }

    private void UpdateStrip()
    {
        if ((screen.Visibility == Visibility.Visible) == settings.ScreenEnabled && (icon.Visibility == Visibility.Visible) == ShowEthernet)
            return;
        Hide();
        screen.Visibility = settings.ScreenEnabled ? Visibility.Visible : Visibility.Collapsed;
        icon.Visibility = ShowEthernet ? Visibility.Visible : Visibility.Collapsed;
    }
    private nint taskbar;
    private bool isProbing;
    private int? pendingDelay;
    private bool closing;
    private bool visible;
    private PixelRect position;
    private nint confirmedTray;
    private int safeLeft;
    private long? missingSince;
    private bool trackingLeave;
    private PixelRect destination;
    private int startX;
    private long? motionStart;
    private string? lastStatus;

    private Settings settings;
    private SettingsWindow? dialog;
    private long? disconnectedSince;
    private bool HiddenBySetting => settings.HideDisconnected && icon.Disconnected &&
        disconnectedSince is long since && Stopwatch.GetElapsedTime(since).TotalSeconds >= 5;

    private void UpdateLinkVisibility()
    {
        if (!icon.Disconnected)
            disconnectedSince = null;
        else
            disconnectedSince ??= Stopwatch.GetTimestamp();
        UpdateStrip();
        RequestRefresh();
    }

    internal void Preview(int size, double speed)
    {
        icon.Preview(size, speed);
        screen.Preview(size, speed);
        RequestRefresh();
    }

    internal void Apply(Settings updated)
    {
        if (updated.Adapter != settings.Adapter)
        {
            disconnectedSince = null;
            icon.SelectAdapter(updated.Adapter);
        }
        settings = updated;
        ConfigureTools();
        icon.MonitorLink(settings.HideDisconnected);
        Preview(updated.Size, updated.Speed);
    }

    private void OpenSettings()
    {
        if (screenTap.InUse) return;
        try
        {
            if (dialog == null)
            {
                dialog = new SettingsWindow(this, settings);
                dialog.Closed += (_, _) => dialog = null;
                dialog.Show();
            }
            if (dialog.WindowState == System.Windows.WindowState.Minimized)
                dialog.WindowState = System.Windows.WindowState.Normal;
            dialog.Topmost = true;
            dialog.Activate();
            dialog.Topmost = false;
        }
        catch (Exception error)
        {
            dialog = null;
            StageLog.Write($"Settings failed: {error}");
            System.Windows.MessageBox.Show($"无法打开设置：{error.GetBaseException().Message}", "TapBar");
        }
    }

    private void OpenMenu(bool forScreen)
    {
        CancelPointer();
        // WPF looks up this key from the owning Popup, outside the menu's resource tree.
        System.Windows.Application.Current.Resources[System.Windows.SystemParameters.MenuPopupAnimationKey] = PopupAnimation.None;
        var menu = new System.Windows.Controls.ContextMenu
        {
            PlacementTarget = forScreen ? screen : icon, Placement = PlacementMode.Top, ClipToBounds = true, Opacity = 0
        };
        menu.Opened += (_, _) =>
        {
            menu.UpdateLayout();
            if (VisualTreeHelper.GetChildrenCount(menu) > 0 &&
                VisualTreeHelper.GetChild(menu, 0) is System.Windows.UIElement content)
            {
                var offset = new TranslateTransform();
                content.RenderTransform = offset;
                offset.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(menu.ActualHeight, 0, TimeSpan.FromMilliseconds(185 / icon.Speed))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }
            menu.Opacity = 1;
        };
        void Add(string title, Action action)
        {
            var item = new System.Windows.Controls.MenuItem { Header = title };
            item.Click += (_, _) => dispatcher.InvokeAsync(action, DispatcherPriority.Background);
            menu.Items.Add(item);
        }
        Add("设置", OpenSettings);
        if (forScreen)
            Add(screenTap.Active ? "恢复实体屏" : "切到独立虚拟屏", screenTap.Toggle);
        else
            Add("重新检测状态", icon.Refresh);
        menu.Items.Add(new System.Windows.Controls.Separator());
        Add("退出", Exit);
        menu.IsOpen = true;
    }

    internal TaskbarOverlay(Settings settings, EthernetAdapter adapter)
    {
        this.settings = settings;
        icon = new EthernetIcon(settings.Size, adapter);
        icon.MonitorLink(settings.HideDisconnected);
        icon.StateChanged += UpdateLinkVisibility;
        icon.Preview(settings.Size, settings.Speed);
        debounce = new DispatcherTimer(TimeSpan.FromMilliseconds(12), DispatcherPriority.Background,
            OnDebounce, dispatcher);
        reconciliation = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background,
            (_, _) => RequestRefresh(), dispatcher);
        taskbarEvent = OnTaskbarEvent;
        pressWatch = new DispatcherTimer(DispatcherPriority.Input, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        pressWatch.Tick += CheckPress;

        // This top-level handle survives Explorer rebuilds and receives broadcasts and --exit.
        host = new HwndSource(new HwndSourceParameters(WindowTitle)
        {
            WindowStyle = WsPopup,
            ExtendedWindowStyle = WsExToolWindow | WsExNoActivate,
            UsesPerPixelOpacity = true,
            Width = 1,
            Height = 1
        });
        screenTap = new ScreenTap(host.Handle);
        screenTap.Changed += () => screen.SetState(screenTap.Active);
        screen.Preview(settings.Size, settings.Speed);
        AutomationProperties.SetName(screen, "ScreenTap");
        AutomationProperties.SetName(icon, "EtherTap");
        strip.Children.Add(screen);
        strip.Children.Add(icon);
        ConfigureTools();
        host.AddHook(WindowMessage);
        screen.MouseRightButtonUp += (_, _) => OpenMenu(true);
        window = host;
        icon.MouseRightButtonUp += (_, _) =>
        {
            if (!icon.Busy)
                OpenMenu(false);
        };

        RequestRefresh();
    }

    private void RequestRefresh(int delay = 12)
    {
        if (closing)
            return;

        // Coalesce short event bursts without continually postponing the update.
        if (isProbing)
        {
            pendingDelay = Math.Min(pendingDelay ?? delay, delay);
            return;
        }
        if (debounce.IsEnabled && debounce.Interval.TotalMilliseconds <= delay)
            return;
        debounce.Interval = TimeSpan.FromMilliseconds(delay);
        debounce.Start();
    }

    private async void OnDebounce(object? sender, EventArgs args)
    {
        debounce.Stop();
        if (isProbing || closing)
            return;

        isProbing = true;
        pendingDelay = null;
        try
        {
            WatchTaskbar(TaskbarProbe.FindTaskbar());
            UpdateStrip();
            if (Slots == 0)
            {
                Hide();
                Report("Hidden by preference: Ethernet disconnected.");
                return;
            }
            var area = TaskbarProbe.ReadArea(taskbar);
            if (area is null || !area.Value.CanDisplay)
            {
                Hide();
                Report(area is null ? "Main taskbar unavailable." : "Taskbar is hidden, moving, or vertical.");
                return;
            }

            var size = icon.IconSize;
            int slots = Slots;
            var tray = confirmedTray;
            // Bound abandoned UI Automation calls if Explorer stops answering.
            if (!probeSlots.Wait(0))
                return;
            var result = await Task.Run(() =>
            {
                try { return TaskbarProbe.Locate(area.Value, size, tray, slots); }
                finally { probeSlots.Release(); }
            }).WaitAsync(TimeSpan.FromSeconds(2));
            if (closing || rebuild || slots != Slots)
                return;

            var current = TaskbarProbe.FindTaskbar();
            if (size != icon.IconSize || current != taskbar || TaskbarProbe.ReadArea(taskbar) != area)
            {
                if (current != taskbar)
                    Hide();
                RequestRefresh();
                return;
            }

            if (result.Placement is { } placement)
            {
                missingSince = null;
                confirmedTray = result.ConfirmedTray;
                safeLeft = result.SafeLeft;
                icon.UpdateTheme();
                screen.UpdateTheme();
                Place(placement, placement.Right + area.Value.Scale(3));
            }
            else if (result.Blocked)
            {
                Hide();
            }
            else
            {
                RetryTransientFailure();
            }

            var bar = area.Value;
            Report($"{result.Status} WindowVisible={visible} Taskbar={bar.Bounds} Monitor={bar.Monitor} "
                + $"DPI={bar.Dpi} AutoHide={bar.AutoHide} Chevron={result.Chevron} Overlay={result.Placement}");
        }
        catch (Exception exception)
        {
            if (!closing)
            {
                RetryTransientFailure();
                Report($"Could not refresh taskbar position ({exception.GetType().Name}): {exception.Message}");
            }
        }
        finally
        {
            isProbing = false;
            if (pendingDelay is int delay)
                RequestRefresh(delay);
        }
    }

    private void RetryTransientFailure()
    {
        if (!visible)
            return;
        missingSince ??= Stopwatch.GetTimestamp();
        if (Stopwatch.GetElapsedTime(missingSince.Value).TotalMilliseconds >= 500)
            Hide();
        else
            RequestRefresh(65);
    }

    private void WatchTaskbar(nint handle)
    {
        if (!rebuild && taskbar == handle && !window.IsDisposed && (window == host || IsChild(handle, window.Handle)))
            return;

        rebuild = false;
        lastStatus = null;
        Hide();
        ClearHooks();
        DetachWindow();
        confirmedTray = 0;
        taskbar = handle;
        StageLog.Write($"Main taskbar HWND=0x{taskbar:X}.");
        if (taskbar == 0 || GetWindowThreadProcessId(taskbar, out var explorer) == 0)
            return;

        // A top-level popup can fall behind the shell's foreground band. A layered
        // child follows the taskbar in the same composition pass without re-raising it.
        try
        {
            window = new HwndSource(new HwndSourceParameters("TapBar.Icon")
            {
                ParentWindow = taskbar,
                WindowStyle = WsChild | WsClipSiblings,
                ExtendedWindowStyle = WsExToolWindow | WsExNoActivate,
                UsesPerPixelTransparency = true,
                Width = 1,
                Height = 1
            });
            window.AddHook(WindowMessage);
            StageLog.Write($"Taskbar child HWND=0x{window.Handle:X}.");
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            DetachWindow();
            StageLog.Write($"Child unavailable, using overlay: {error.Message}");
            InstallHook(EventSystemForeground, EventSystemForeground, 0);
        }
        window.RootVisual = strip;
        InstallHook(EventObjectDestroy, EventObjectFocus, explorer);
        InstallHook(EventObjectLocationChange, EventObjectLocationChange, explorer);
    }

    private void DetachWindow()
    {
        if (!window.IsDisposed)
        {
            window.RootVisual = null;
            if (window != host)
                window.Dispose();
        }
        window = host;
    }

    private void InstallHook(uint first, uint last, uint process)
    {
        var hook = SetWinEventHook(first, last, 0, taskbarEvent, process, 0, WineventSkipOwnProcess);
        if (hook != 0)
            hooks.Add(hook);
    }

    private void OnTaskbarEvent(nint hook, uint eventType, nint hwnd, int objectId,
        int childId, uint threadId, uint time)
    {
        if (closing || hwnd == 0)
            return;

        if (window == host && (eventType == EventSystemForeground || eventType == EventObjectReorder))
        {
            if (visible)
                PositionWindow(position);
            if (eventType == EventSystemForeground)
                RequestRefresh();
        }
        if (hwnd != taskbar && !IsChild(taskbar, hwnd))
            return;

        // Hide immediately if the taskbar moves away, even while UI Automation is busy.
        if (hwnd == taskbar && objectId == 0 && childId == 0
            && (eventType is EventObjectDestroy or EventObjectHide
                || (visible && GetWindowRect(taskbar, out var rect) && !rect.Contains(position))))
        {
            Hide();
        }

        if (visible && (eventType == EventObjectFocus || eventType == EventObjectReorder))
            PositionWindow(position);
        if (visible && Slots > 0 && hwnd == confirmedTray && eventType == EventObjectLocationChange
            && TaskbarProbe.ReadArea(taskbar) is { CanDisplay: true } area && area.Tray == confirmedTray)
        {
            // Follow the native notification area immediately. UIA validates the remaining space in parallel.
            var target = area.PlaceLeftOf(area.TrayBounds, icon.IconSize, Slots);
            if (area.VisibleBounds.Contains(target) && target.Left >= safeLeft)
                Place(target, area.TrayBounds.Left);
        }
        RequestRefresh();
    }

    private void CheckPress(object? sender, EventArgs args)
    {
        // A non-activating window can lose both mouse-up and leave to the foreground app.
        const int vkLeftButton = 1;
        if (!GetCursorPos(out var cursor) || !position.Contains(cursor.X, cursor.Y)
            || GetKeyState(vkLeftButton) >= 0)
            CancelPointer();
    }

    private void CancelPointer()
    {
        pressWatch.Stop();
        trackingLeave = false;
        pressedScreen = null;
        screen.Cancel();
        icon.CancelInteraction();
    }

    private nint WindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if ((dialog == null || message != 0x312) && hwnd == host.Handle && screenTap.Process(message, wParam, lParam))
        {
            handled = true;
            return 0;
        }
        if (message == WmMouseActivate)
        {
            handled = true;
            return MaNoActivate;
        }

        if (message == WmClose && hwnd == host.Handle)
        {
            handled = true;
            Exit();
        }
        else if (message is WmMouseLeave or WmCancelMode or WmCaptureChanged)
        {
            CancelPointer();
        }
        else if (visible && message is WmMouseMove or WmLeftButtonDown or WmLeftButtonDoubleClick or WmLeftButtonUp)
        {
            // Client coordinates are signed physical pixels, just like the taskbar bounds.
            int x = (short)lParam;
            int y = (short)(lParam >> 16);
            if (x < 0 || y < 0 || x >= position.Width || y >= position.Height || motionStart.HasValue)
            {
                CancelPointer();
                return 0;
            }
            if (!trackingLeave)
                trackingLeave = TrackLeave(hwnd);
            if (position.Width != Slots * position.Height)
            {
                CancelPointer();
                return 0;
            }
            bool onScreen = settings.ScreenEnabled && x < position.Height;
            if (pressedScreen is bool original && onScreen != original)
            {
                CancelPointer();
                return 0;
            }
            if (message == WmMouseMove)
            {
                if (onScreen) { icon.CancelInteraction(); screen.Hover(); }
                else { screen.Cancel(); icon.Hover(); }
            }
            else if (message == WmLeftButtonUp)
            {
                pressWatch.Stop();
                bool valid = pressedScreen == onScreen;
                pressedScreen = null;
                if (valid && onScreen)
                {
                    screen.Cancel();
                    StageLog.Write("ScreenTap button");
                    dispatcher.InvokeAsync(screenTap.Toggle);
                }
                else if (valid) icon.Release();
            }
            else
            {
                if (dialog != null)
                {
                    OpenSettings();
                    return 0;
                }
                pressedScreen = onScreen;
                if (onScreen) screen.Press(); else icon.Press();
                pressWatch.Start();
            }
        }
        else if ((uint)message == RestoreMessage || (uint)message == taskbarCreated
            || message is WmDisplayChange or 0x031E /* WM_DWMCOMPOSITIONCHANGED */ or WmDpiChanged)
        {
            if ((uint)message == RestoreMessage)
            {
                dispatcher.InvokeAsync(OpenSettings);
                icon.Refresh();
                return 0;
            }
            if (message != WmDpiChanged)
            {
                rebuild = true;
                StageLog.Write($"Rebuilding taskbar surface: {((uint)message == RestoreMessage ? "relaunch" : message.ToString("X"))}");
            }
            CancelPointer();
            StopMotion();
            RequestRefresh();
            icon.Refresh();
        }
        else if (message is WmThemeChanged or WmSettingChange)
        {
            RequestRefresh();
        }

        return 0;
    }

    private void Place(PixelRect placement, int edge)
    {
        if (visible && placement == destination && (motionStart.HasValue || position == placement)
            && position.Left >= safeLeft && position.Right <= edge)
        {
            PositionWindow(position);
            return;
        }

        StopMotion();
        destination = placement;
        CancelPointer();
        if (!visible || position.Top != placement.Top || position.Height != placement.Height)
        {
            PositionWindow(placement);
            return;
        }

        // Never animate through the chevron or an app button that has just occupied the old slot.
        startX = Math.Clamp(position.Left, safeLeft, edge - placement.Width);
        PositionWindow(placement.AtX(startX));
        if (startX == placement.Left || destination != placement)
            return;
        motionStart = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += MoveFrame;
    }

    private void MoveFrame(object? sender, EventArgs args)
    {
        if (motionStart is not long start)
            return;
        var progress = Math.Min(1, Stopwatch.GetElapsedTime(start).TotalMilliseconds * icon.Speed / 115);
        int x = destination.Left + (int)Math.Round((startX - destination.Left) * Math.Pow(1 - progress, 3));
        if (x != position.Left)
            PositionWindow(destination.AtX(x), moveOnly: true);
        if (x == destination.Left)
            StopMotion();
    }

    private void StopMotion()
    {
        if (motionStart == null)
            return;
        CompositionTarget.Rendering -= MoveFrame;
        motionStart = null;
    }

    private void PositionWindow(PixelRect placement, bool moveOnly = false)
    {
        if (window.IsDisposed)
        {
            RequestRefresh();
            return;
        }
        var flags = SwpNoActivate | SwpNoOwnerZOrder;
        var shown = visible && IsWindowVisible(window.Handle);
        var inPlace = shown && position == placement && GetWindowRect(window.Handle, out var bounds) && bounds == placement;
        if (!shown)
            flags |= SwpShowWindow;
        var origin = new System.Drawing.Point(placement.Left, placement.Top);
        nint insertAfter = 0;
        nint fallback = 0;
        if (window != host)
        {
            if (inPlace && GetWindow(window.Handle, GwHwndPrev) == 0)
                return;
            if (!ScreenToClient(taskbar, ref origin))
                return;
            if (moveOnly)
                flags |= SwpNoZOrder;
        }
        else
        {
            var previous = moveOnly ? 0 : GetWindow(taskbar, GwHwndPrev);
            if (moveOnly || previous == window.Handle)
            {
                if (inPlace)
                    return;
                flags |= SwpNoZOrder;
            }
            else
            {
                var topmost = (GetWindowLongPtr(taskbar, GwlExStyle) & WsExTopmost) != 0;
                var previousTopmost = previous != 0 && (GetWindowLongPtr(previous, GwlExStyle) & WsExTopmost) != 0;
                fallback = topmost ? HwndTopmost : HwndNotTopmost;
                insertAfter = previous != 0 && topmost == previousTopmost ? previous : fallback;
            }
        }

        bool Apply(nint after) => SetWindowPos(window.Handle, after, origin.X, origin.Y,
            placement.Width, placement.Height, flags);
        if (!Apply(insertAfter) && (insertAfter == fallback || !Apply(fallback)))
        {
            var error = Marshal.GetLastWin32Error();
            StopMotion();
            destination = position;
            StageLog.Write($"Could not position the overlay (Win32 error {error}).");
            return;
        }

        position = placement;
        visible = true;
    }

    private void Hide()
    {
        StopMotion();
        missingSince = null;
        if (!visible)
            return;

        // SetWindowPos/ShowWindow can dispatch window messages synchronously.
        visible = false;
        CancelPointer();
        if (!window.IsDisposed)
            ShowWindow(window.Handle, SwHide);
    }

    private void Report(string status)
    {
        if (status == lastStatus)
            return;

        lastStatus = status;
        StageLog.Write(status);
    }

    private void Exit()
    {
        closing = true;
        System.Windows.Application.Current.Shutdown();
    }

    private void ClearHooks()
    {
        foreach (var hook in hooks)
            UnhookWinEvent(hook);
        hooks.Clear();
    }

    public void Dispose()
    {
        closing = true;
        debounce.Stop();
        reconciliation.Stop();
        ClearHooks();
        StopMotion();
        CancelPointer();
        DetachWindow();
        screenTap.Dispose();
        host.Dispose();
    }
}
