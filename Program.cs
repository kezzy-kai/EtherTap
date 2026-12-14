using System.IO;
using System.Security.Principal;
using System.Windows.Threading;

namespace TapBar;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--exit"])
        {
            var overlay = NativeMethods.FindWindow(null, TaskbarOverlay.WindowTitle);
            return overlay == 0 || NativeMethods.PostMessage(overlay, NativeMethods.WmClose, 0, 0) ? 0 : 1;
        }

        if (NativeMethods.FindWindow(null, "EtherTap · Taskbar") != 0 && !args.Contains("--probe"))
        {
            System.Windows.MessageBox.Show("旧版 EtherTap 正在运行。请先右键旧版图标，选择“退出”，再启动 TapBar。网卡状态会保留。", "TapBar");
            return 1;
        }

        Guid? target = null;
        if (args is ["--adapter", var id, ..])
        {
            if (!Guid.TryParse(id, out var guid))
                return 2;
            target = guid;
            args = args[2..];
        }

        var settings = Settings.Load();
        var adapter = new EthernetAdapter(target ?? settings.Adapter);
        if (args is ["--probe"])
        {
            var state = adapter.ReadAsync().GetAwaiter().GetResult();
            Console.WriteLine(state);
            return state.Enabled.HasValue ? 0 : 1;
        }

        var user = WindowsIdentity.GetCurrent().User?.Value;
        using var instance = new Mutex(true, $@"Local\TapBar.{user}", out var firstInstance);
        if (!firstInstance)
        {
            for (int attempt = 0; attempt < 20; attempt++)
            {
                var host = NativeMethods.FindWindow(null, TaskbarOverlay.WindowTitle);
                if (host != 0 && NativeMethods.PostMessage(host, TaskbarOverlay.RestoreMessage, 0, 0))
                    return 0;
                Thread.Sleep(100);
            }
            System.Windows.MessageBox.Show("已有实例，但无法找到任务栏窗口。请退出旧实例后重试。", "TapBar");
            return 1;
        }

        try
        {
            var size = args switch
            {
                [] => settings.Size,
                ["--size", "standard" or "标准" or "medium"] => 22,
                ["--size", "small"] => 18,
                ["--size", "large"] => 26,
                ["--size", var value] when int.TryParse(value, out int dips) && dips is >= 14 and <= 36 => dips,
                _ => 0
            };
            if (size == 0)
            {
                StageLog.Write("Usage: TapBar.exe [--size small|standard|large|14..36] or --exit");
                return 2;
            }

            StageLog.Write($"TapBar 2.0 preview started. Size={(size == 22 ? "标准" : size.ToString())} ({size} DIP).");
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
#pragma warning disable WPF0001
            app.ThemeMode = System.Windows.ThemeMode.System;
#pragma warning restore WPF0001
            using var overlay = new TaskbarOverlay(settings with { Size = size, Adapter = target ?? settings.Adapter }, adapter);
            app.Run();
            return 0;
        }
        catch (Exception exception)
        {
            StageLog.Write($"Fatal error: {exception}");
            return 1;
        }
    }
}

internal static class StageLog
{
    private static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TapBar");

    internal static void Write(string message)
    {
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            var path = Path.Combine(DirectoryPath, "TapBar.log");
            if (File.Exists(path) && new FileInfo(path).Length >= 256 * 1024)
                File.Move(path, Path.Combine(DirectoryPath, "TapBar.previous.log"), overwrite: true);

            File.AppendAllText(path, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
        }
        catch (IOException)
        {
            // Diagnostics must not prevent the overlay from running.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
