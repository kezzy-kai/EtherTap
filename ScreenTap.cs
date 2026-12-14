using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace TapBar;

internal sealed class ScreenTap : IDisposable
{
    [DllImport("user32.dll", SetLastError=true)] private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint window, int id);
    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);

    private const int Shortcut=0x516;
    private readonly nint host;
    private readonly WakeInput input;
    private readonly DispatcherTimer health = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
    private readonly object gate = new();
    private DisplayLayout? original;
    private VirtualMonitor? monitor;
    private volatile bool disposed;
    private bool enabled, registered, busy, moveWake, checking;
    private long readyAt;
    private int wakeDelay=500;
    private bool otherSession, pendingWake;
    private long otherLastSeen;
    internal bool Active { get; private set; }
    internal string ShortcutStatus { get; private set; } = "";
    internal event Action? Changed;
    internal bool InUse => Active || busy;

    internal ScreenTap(nint host)
    {
        this.host=host;
        input=new(host);
        health.Tick += CheckSession;
    }

    internal void Configure(bool on, bool hotkey, bool move, int delay)
    {
        enabled=on;
        moveWake=move;
        wakeDelay=delay;
        if (registered && !(on && hotkey))
        {
            UnregisterHotKey(host, Shortcut);
            registered=false;
        }
        if (!registered && on && hotkey)
            registered=RegisterHotKey(host, Shortcut, 0x4009, 0x4C); // Win+Alt+L, no repeat
        ShortcutStatus=registered ? "Win + Alt + L" : on && hotkey ? "快捷键已被占用" : "快捷键已关闭";
        StageLog.Write($"ScreenTap · {ShortcutStatus}");
    }

    internal bool Process(int message, nint key, nint data)
    {
        if (disposed || !enabled) return false;
        if (message==0x312 && key==Shortcut && registered)
        {
            if (!busy) { StageLog.Write("ScreenTap hotkey"); ui.InvokeAsync(Toggle); }
            return true;
        }
        if (message==0xFE || message==NativeMethods.WmDisplayChange) input.Reset();
        if (message==0xFF && Active && !busy && !pendingWake && !otherSession && Environment.TickCount64 >= readyAt &&
            input.ShouldWake(data,moveWake,wakeDelay))
        {
            pendingWake=true;
            ui.InvokeAsync(ConfirmLocalWake);
        }
        return false;
    }

    private async void ConfirmLocalWake()
    {
        try
        {
            if (!Active || busy || disposed) return;
            // A display hotplug may have happened before the periodic check saw it.
            var state=await Task.Run(() => DisplayLayout.Read(true));
            if (Active && !busy && !disposed && !state.Foreign && state.OnlyOurs && !otherSession)
                ChangeDisplay(true);
        }
        catch (Exception e) { StageLog.Write("Wake deferred: "+e.Message); }
        finally { pendingWake=false; input.Reset(); }
    }

    private void Enter()
    {
        var before=DisplayLayout.Read();
        var inventory=DisplayLayout.Read(true);
        if (before.Active.Length==0 || before.Foreign || inventory.Foreign ||
            inventory.Outputs.Any(o=>o.Ours) || before.Active.Any(o=>o.Ours))
            throw new InvalidOperationException("发现已有虚拟屏或正在串流。请先结束相关会话，原布局未改动。");
        original=before;
        StageLog.Write("ScreenTap before: "+before.Summary);
        monitor=new VirtualMonitor();
        var timer=Stopwatch.StartNew();
        while(timer.ElapsedMilliseconds<6000 && !disposed && !monitor.Lost)
        {
            Thread.Sleep(120);
            var layout=DisplayLayout.Read(true);
            if (layout.Foreign) throw new InvalidOperationException("检测到其他串流屏，取消切换。");
            if (!layout.Outputs.Any(o=>o.Ours)) continue;
            layout.UseOnlyVirtual();
            var current=DisplayLayout.Read();
            if (!current.OnlyOurs) throw new InvalidOperationException("无法确认独立虚拟屏，已请求恢复。");
            StageLog.Write("ScreenTap active: "+current.Summary);
            return;
        }
        throw new InvalidOperationException("等待独立虚拟屏超时。");
    }

    private void Leave()
    {
        var saved=original;
        if (saved==null) return;
        original=null;
        Exception? problem=null;
        try
        {
            var current=DisplayLayout.Read();
            // Never replay a topology over a foreign streaming screen.
            if (!current.Foreign && !current.Matches(saved)) saved.Restore();
        }
        catch (Exception e) { problem=e; }
        finally { monitor?.Dispose(); monitor=null; }
        for (int i=0; i<5; i++)
        {
            Thread.Sleep(260);
            try
            {
                var actual=DisplayLayout.Read();
                if (actual.Foreign || actual.Matches(saved))
                {
                    StageLog.Write("ScreenTap returned: "+actual.Summary);
                    return;
                }
                if (i==2) saved.Restore();
            }
            catch (Exception e) { problem=e; }
        }
        throw new InvalidOperationException("显示布局可能已变化，请检查实体屏。" + problem?.Message);
    }

    private void Switch(bool enter)
    {
        lock (gate)
        {
            if (!enter || disposed) { Leave(); return; }
            try { Enter(); }
            catch { Leave(); throw; }
        }
    }

    private async void CheckSession(object? sender, EventArgs e)
    {
        if (!Active || busy || checking || disposed) return;
        checking=true;
        try
        {
            var current=await Task.Run(() => DisplayLayout.Read(true));
            if (!Active || busy || disposed) return;
            if (current.Foreign)
            {
                otherSession=true;
                otherLastSeen=Environment.TickCount64;
                input.Reset();
                return;
            }
            // Give Sunshine time to finish its own display restoration.
            if (otherSession && Environment.TickCount64-otherLastSeen < 6000) return;
            if (otherSession) input.Reset();
            otherSession=false;
            if (monitor?.Lost==true || !current.OnlyOurs)
            {
                StageLog.Write("ScreenTap display changed; returning instead of overriding external changes.");
                Toggle();
            }
        }
        catch(Exception error) { StageLog.Write(error.Message); }
        finally { checking=false; }
    }

    internal void Toggle() => ChangeDisplay(false);

    private async void ChangeDisplay(bool verifiedWake)
    {
        if (!enabled || busy || disposed) return;
        busy=true;
        bool enter=!Active;
        try
        {
            if (!enter && !verifiedWake && (await Task.Run(() => DisplayLayout.Read(true))).Foreign)
            {
                StageLog.Write("ScreenTap toggle deferred to the active streaming display.");
                return;
            }
            if (enter)
            {
                if (!input.Listen(true) && !registered) throw new InvalidOperationException("未能注册唤醒方式，已取消切换。");
                if (SetThreadExecutionState(0x80000003)==0)
                    throw new InvalidOperationException("Windows 未接受防息屏请求，已取消切换。");
            }
            await Task.Run(() => Switch(enter));
            Active=enter && !disposed;
            if (Active)
            {
                otherSession=false;
                readyAt=Environment.TickCount64+150;
                input.Reset();
                health.Start();
            }
        }
        catch (Exception e)
        {
            Active=monitor!=null;
            StageLog.Write("ScreenTap: "+e);
            if (!disposed) MessageBox.Show(e.Message,"ScreenTap",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
        finally
        {
            if (!Active)
            {
                health.Stop();
                input.Listen(false);
                SetThreadExecutionState(0x80000000);
            }
            busy=false;
            if (!disposed) Changed?.Invoke();
        }
    }

    public void Dispose()
    {
        disposed=true;
        health.Stop();
        input.Listen(false);
        if (registered) UnregisterHotKey(host,Shortcut);
        try { lock(gate) Leave(); }
        catch(Exception e) { StageLog.Write(e.Message); }
        SetThreadExecutionState(0x80000000);
    }
}
