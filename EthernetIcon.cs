using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;

namespace EtherTap;

internal sealed class EthernetIcon : FrameworkElement
{
    private enum Interaction { Idle, Pressed, Switching, RollingBack }

    private static readonly Geometry Socket = Geometry.Parse(
        "M 4,4.5 H 20 Q 21,4.5 21,5.5 V 13.5 H 17.5 V 16 H 15.5 V 19.5 "
        + "H 8.5 V 16 H 6.5 V 13.5 H 3 V 5.5 Q 3,4.5 4,4.5 Z "
        + "M 7.5,5 V 8.5 M 10.5,5 V 8.5 M 13.5,5 V 8.5 M 16.5,5 V 8.5");
    private static readonly Brush HitArea = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
    private static readonly DependencyProperty HoverAmount = AnimationChannel(nameof(HoverAmount));
    private static readonly DependencyProperty PressAmount = AnimationChannel(nameof(PressAmount));
    private static readonly DependencyProperty SlashProgress = AnimationChannel(nameof(SlashProgress));
    private static readonly DependencyProperty Brightness = AnimationChannel(nameof(Brightness), 0.91);

    private readonly PreviewTip tip = new();
    private readonly DispatcherTimer tipDelay = new();
    private Interaction interaction;
    private bool hovered;
    private EthernetAdapter adapter;
    private readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromSeconds(8) };
    private AdapterState state = new(null, "正在检测网卡");
    private bool reading;
    private int revision;
    private Color foreground;

    internal int IconSize { get; private set; }
    internal double Speed { get; private set; } = 1;
    internal bool Busy => interaction != Interaction.Idle;
    internal bool Disconnected => state.Disconnected;
    internal event Action? StateChanged;

    internal void MonitorLink(bool enabled)
    {
        refresh.Interval = TimeSpan.FromSeconds(enabled ? 2 : 8);
    }

    internal void Preview(int size, double speed)
    {
        IconSize = size;
        Speed = speed;
        InvalidateVisual();
    }

    internal void SelectAdapter(Guid? id)
    {
        revision++;
        adapter = new EthernetAdapter(id);
        state = new(null, "正在检测网卡");
        Refresh();
    }

    static EthernetIcon()
    {
        Socket.Freeze();
        HitArea.Freeze();
    }

    internal EthernetIcon(int iconSize, EthernetAdapter adapter)
    {
        IconSize = iconSize;
        this.adapter = adapter;
        refresh.Tick += (_, _) => Refresh();
        Loaded += (_, _) =>
        {
            refresh.Start();
            Refresh();
        };
        Unloaded += (_, _) => refresh.Stop();
        tip.PlacementTarget = this;
        tipDelay.Tick += (_, _) =>
        {
            tipDelay.Stop();
            if (hovered && interaction == Interaction.Idle && IsVisible)
                ShowStatus();
        };
        UpdateTheme();
    }

    internal void UpdateTheme()
    {
        var light = Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "SystemUsesLightTheme", 0) is 1;
        var color = SystemParameters.HighContrast
            ? SystemColors.WindowTextColor
            : light ? Color.FromRgb(18, 18, 18) : Color.FromRgb(255, 255, 255);
        if (foreground == color)
            return;

        foreground = color;
        tip.Background = SystemParameters.HighContrast ? SystemColors.WindowBrush
            : new SolidColorBrush(light ? Color.FromRgb(250, 250, 250) : Color.FromRgb(44, 44, 44));
        tip.Foreground = new SolidColorBrush(color);
        tip.BorderBrush = new SolidColorBrush(Color.FromArgb(38, color.R, color.G, color.B));
        InvalidateVisual();
    }

    private void ShowTip(string message, string? detail = null)
    {
        tip.Tag = detail ?? state.Detail;
        tip.Content = message;
        tip.IsOpen = true;
    }

    private void ScheduleTip(int milliseconds)
    {
        tipDelay.Stop();
        tipDelay.Interval = TimeSpan.FromMilliseconds(milliseconds);
        tipDelay.Start();
    }

    internal void Hover()
    {
        if (hovered)
            return;

        hovered = true;
        Animate(HoverAmount, 1, 135);
        if (interaction == Interaction.Idle)
            ScheduleTip(550);
    }

    internal void Press()
    {
        if (interaction != Interaction.Idle)
            return;

        Hover();
        tipDelay.Stop();
        tip.IsOpen = false;
        interaction = Interaction.Pressed;
        Animate(PressAmount, 1, 90);
    }

    internal void CancelInteraction()
    {
        tipDelay.Stop();
        tip.IsOpen = false;
        if (hovered)
        {
            hovered = false;
            Animate(HoverAmount, 0, 135);
        }
        if (interaction == Interaction.Pressed)
        {
            interaction = Interaction.Idle;
            Animate(PressAmount, 0, 90);
        }
    }

    private void ShowStatus()
    {
        if (state.Error != null || state.Enabled is not bool enabled)
        {
            ShowTip(state.Error ?? "点击重新检测");
            return;
        }

        var action = enabled ? "点击禁用" : "点击启用";
        ShowTip(enabled ? "Ethernet Enabled" : "Ethernet Disabled", $"{action} · {state.Detail}");
    }
    internal async void Refresh()
    {
        if (reading || interaction != Interaction.Idle)
            return;
        reading = true;
        int generation = revision;
        var actual = await adapter.ReadAsync();
        reading = false;
        if (generation != revision)
        {
            Refresh();
            return;
        }
        if (interaction != Interaction.Idle || actual == state)
            return;

        var previous = state;
        state = actual;
        StateChanged?.Invoke();
        StageLog.Write($"Detected {state}");
        if (actual.Enabled is bool enabled && previous.Enabled != enabled)
            TransitionTo(!enabled);
        if (tip.IsOpen && !tipDelay.IsEnabled)
            ShowStatus();
    }

    internal async void Release()
    {
        if (interaction != Interaction.Pressed)
            return;

        Animate(PressAmount, 0, 90);
        if (state.Enabled is not bool original)
        {
            interaction = Interaction.Idle;
            ShowTip("正在重新检测");
            Refresh();
            ScheduleTip(1200);
            return;
        }

        revision++;
        interaction = Interaction.Switching;
        var enable = !original;
        var animated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TransitionTo(!enable, () => animated.TrySetResult());
        var verification = await adapter.SetAsync(enable);
        StageLog.Write($"Verification requested={enable}, result={verification}");
        if (verification.Enabled != enable || verification.Error != null)
        {
            interaction = Interaction.RollingBack;
            var error = verification.Error ?? "网卡切换失败";
            state = verification;
            TransitionTo(!(verification.Enabled ?? original), () => FinishTransition(error));
            return;
        }

        await animated.Task;
        state = verification;
        FinishTransition(null);
    }

    private void FinishTransition(string? error)
    {
        interaction = Interaction.Idle;
        StateChanged?.Invoke();
        if (hovered)
        {
            if (error != null)
                ShowTip(error);
            ScheduleTip(error == null ? 550 : 2200);
        }
        if (error != null)
            Refresh();
    }

    private void TransitionTo(bool targetDisabled, Action? done = null)
    {
        Animate(Brightness, targetDisabled ? 0.50 : 0.91, 225);
        Animate(SlashProgress, targetDisabled ? 1 : 0, 225, done);
    }

    private static DependencyProperty AnimationChannel(string name, double initial = 0) =>
        DependencyProperty.Register(name, typeof(double), typeof(EthernetIcon),
            new FrameworkPropertyMetadata(initial, FrameworkPropertyMetadataOptions.AffectsRender));

    private void Animate(DependencyProperty property, double target, int milliseconds, Action? done = null)
    {
        var animation = new DoubleAnimation((double)GetValue(property), target,
            TimeSpan.FromMilliseconds(milliseconds / Speed))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        if (done != null)
            animation.Completed += (_, _) => done();
        BeginAnimation(property, animation);
    }

    protected override void OnRender(DrawingContext context)
    {
        // Keep the transparent margins clickable in a layered Win32 window.
        context.DrawRectangle(HitArea, null, new Rect(RenderSize));
        var size = Math.Min(IconSize, Math.Min(ActualWidth, ActualHeight) - 2);
        if (size <= 0)
            return;

        var hover = (double)GetValue(HoverAmount);
        var press = (double)GetValue(PressAmount);
        var slash = (double)GetValue(SlashProgress);
        var opacity = (double)GetValue(Brightness) + 0.09 * hover;
        var scale = size / 24 * (1 + 0.03 * hover) * (1 - 0.04 * press);
        var pen = new Pen(new SolidColorBrush(foreground), 1.65 + 0.15 * hover)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();

        context.PushTransform(new TranslateTransform(ActualWidth / 2, ActualHeight / 2));
        context.PushTransform(new ScaleTransform(scale, scale));
        context.PushTransform(new TranslateTransform(-12, -12));
        context.PushOpacity(opacity);
        context.DrawGeometry(null, pen, Socket);
        if (slash > 0)
        {
            var reach = 9.5 * slash;
            // Fade the round cap at the origin to avoid a dot on the last frame.
            context.PushOpacity(Math.Min(1, reach * 2));
            context.DrawLine(pen, new Point(12 - reach, 12 - reach), new Point(12 + reach, 12 + reach));
            context.Pop();
        }
        context.Pop();
        context.Pop();
        context.Pop();
        context.Pop();
    }
}
