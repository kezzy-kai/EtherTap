using System.Windows;
using System.ComponentModel;

namespace TapBar;

public partial class SettingsWindow : Window
{
    private static readonly int[] Delays = [150, 300, 500, 1000];
    private static readonly double[] Rates = [0.5, 0.75, 1, 1.25, 1.5, 2];
    private readonly TaskbarOverlay overlay;
    private readonly Settings initial;
    private bool ready;
    private bool saving;
    private bool saved;

    internal SettingsWindow(TaskbarOverlay overlay, Settings initial)
    {
        this.overlay = overlay;
        this.initial = initial;
        InitializeComponent();
        try
        {
            VirtualMonitor.Device();
            VirtualStatus.Text = "Parsec VDA 已就绪   ·   " + overlay.ShortcutStatus;
        }
        catch (Exception e) { VirtualStatus.Text = e.Message; }
        Speed.ItemsSource = Rates.Select(rate => $"{rate:0.##}×");
        Loaded += LoadPorts;
        Closed += (_, _) =>
        {
            if (!saved)
                overlay.Preview(initial.Size, initial.Speed);
        };
    }

    private async void LoadPorts(object sender, RoutedEventArgs args)
    {
        var choices = new List<Port> { new(null, "自动选择 · 优先“以太网”") };
        try { choices.AddRange(await Task.Run(EthernetAdapter.Ports).WaitAsync(TimeSpan.FromSeconds(6))); }
        catch (Exception e) { Error.Text = $"检测失败：{e.Message}"; }
        if (initial.Adapter != null && choices.All(port => port.Id != initial.Adapter))
            choices.Add(new(initial.Adapter, "已选网卡暂不可用"));
        Ports.ItemsSource = choices;
        if (IsVisible)
            Populate(initial);
    }

    private void Populate(Settings settings)
    {
        ready = false;
        Ports.SelectedItem = Ports.Items.Cast<Port>().First(port => port.Id == settings.Adapter);
        Pixels.Value = settings.Size;
        Sizes.SelectedIndex = settings.Size switch { 18 => 0, 22 => 1, 26 => 2, _ => 3 };
        Speed.SelectedIndex = Array.IndexOf(Rates, settings.Speed);
        if (Speed.SelectedIndex < 0)
            Speed.SelectedIndex = 2;
        EnableScreen.IsChecked = settings.ScreenEnabled;
        EnableEthernet.IsChecked = settings.EthernetEnabled;
        Shortcut.IsChecked = settings.UseHotkey;
        MoveWake.IsChecked = settings.MoveWake;
        WakeDelay.SelectedIndex = Array.IndexOf(Delays, settings.WakeDelayMs);
        Startup.IsChecked = settings.Startup;
        HideDisconnected.IsChecked = settings.HideDisconnected;
        ready = true;
        Preview();
    }

    private int SizeValue => Sizes.SelectedIndex switch { 0 => 18, 1 => 22, 2 => 26, _ => (int)Pixels.Value };

    private void Changed(object sender, RoutedEventArgs args)
    {
        if (ready)
            Preview();
    }

    private void Preview()
    {
        Custom.Visibility = Sizes.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
        overlay.Preview(SizeValue, Rates[Speed.SelectedIndex]);
    }

    private void Reset(object sender, RoutedEventArgs args)
    {
        if (ready)
            Populate(new Settings());
    }

    private void Cancel(object sender, RoutedEventArgs args) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        if (saving)
            e.Cancel = true;
        base.OnClosing(e);
    }

    private async void Save(object sender, RoutedEventArgs args)
    {
        if (!ready || saving)
            return;
        if (EnableScreen.IsChecked != true && EnableEthernet.IsChecked != true)
        {
            Error.Text = "请至少保留一个工具。";
            return;
        }
        var updated = new Settings(((Port)Ports.SelectedItem).Id, SizeValue, Rates[Speed.SelectedIndex],
            Startup.IsChecked == true, HideDisconnected.IsChecked == true, EnableScreen.IsChecked == true,
            EnableEthernet.IsChecked == true, Shortcut.IsChecked == true, MoveWake.IsChecked == true,
            WakeDelay.SelectedIndex >= 0 ? Delays[WakeDelay.SelectedIndex] : 500);
        saving = true;
        IsEnabled = false;
        try
        {
            await Task.Run(() => updated.Save(initial));
            overlay.Apply(updated);
            saved = true;
        }
        catch (Exception error) { Error.Text = $"保存失败：{error.Message}"; }
        finally
        {
            saving = false;
            IsEnabled = true;
        }
        if (saved)
            Close();
    }
}
