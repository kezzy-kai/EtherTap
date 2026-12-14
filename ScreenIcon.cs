using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;

namespace TapBar;

internal sealed class ScreenIcon : FrameworkElement
{
    private static readonly Geometry Monitor = Geometry.Parse(
        "M 4,4 H20 Q22,4 22,6 V15 Q22,17 20,17 H4 Q2,17 2,15 V6 Q2,4 4,4 Z M12,17 V20.5 M8,20.5 H16");
    private static readonly Geometry Moon = Geometry.Parse(
        "M 12.2,6.7 A3.85,3.85 0 1 0 16,12 A4.35,4.35 0 0 1 12.2,6.7 Z");
    private static readonly Brush Hit = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
    private readonly ScaleTransform scale = new();
    private readonly PreviewTip tip = new();
    private Brush ink = Brushes.White;
    private int size;
    private double speed = 1;
    private bool pressed, hovered;
    private string shortcut = "";

    internal ScreenIcon()
    {
        RenderTransformOrigin = new Point(0.5, 0.5);
        RenderTransform = scale;
        ToolTip = tip;
        SetState(false);
        UpdateTheme();
    }

    internal void Hint(string text) => tip.Tag = shortcut = text;

    internal void SetState(bool active)
    {
        tip.Content = active ? "ScreenTap · 恢复显示" : "ScreenTap · 黑屏";
        tip.Tag = shortcut;
    }

    internal void UpdateTheme()
    {
        bool light = Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "SystemUsesLightTheme", 0) is 1;
        var next = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : light ? Brushes.Black : Brushes.White;
        if (ink == next && tip.BorderBrush != null && tip.PlacementTarget != null) return;
        ink = next;
        tip.PlacementTarget = this;
        tip.Background = SystemParameters.HighContrast ? SystemColors.WindowBrush :
            new SolidColorBrush(light ? Color.FromRgb(250, 250, 250) : Color.FromRgb(44, 44, 44));
        tip.Foreground = ink;
        tip.BorderBrush = light ? Brushes.LightGray : Brushes.DimGray;
        InvalidateVisual();
    }

    internal void Preview(int pixels, double rate)
    {
        size = pixels;
        speed = rate;
        InvalidateVisual();
    }

    internal void Hover()
    {
        if (pressed || hovered) return;
        hovered = true;
        Animate(1.04);
    }

    internal void Press()
    {
        pressed = true;
        tip.IsOpen = false;
        Animate(0.94);
    }

    internal void Cancel()
    {
        if (!pressed && !hovered) return;
        pressed = hovered = false;
        tip.IsOpen = false;
        Animate(1);
    }

    private void Animate(double to)
    {
        var animation = new DoubleAnimation(to, TimeSpan.FromMilliseconds(115 / speed))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Hit, null, new Rect(RenderSize));
        var ratio = Math.Min(size, Math.Min(ActualWidth, ActualHeight) - 2) / 24d;
        if (ratio <= 0) return;
        dc.PushTransform(new TranslateTransform(ActualWidth / 2, ActualHeight / 2));
        dc.PushTransform(new ScaleTransform(ratio, ratio));
        dc.PushTransform(new TranslateTransform(-12, -12));
        dc.DrawGeometry(null, new Pen(ink, 1.65) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, Monitor);
        dc.DrawGeometry(ink, null, Moon);
        dc.Pop();
        dc.Pop();
        dc.Pop();
    }
}
