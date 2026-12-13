using System.IO;
using System.Security.Principal;
using System.Text.Json;

namespace EtherTap;

internal record Port(Guid? Id, string Label);

internal record Settings(Guid? Adapter = null, int Size = 22, double Speed = 1, bool Startup = false,
    bool HideDisconnected = false)
{
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EtherTap");
    private static readonly string FilePath = Path.Combine(Folder, "settings.json");

    internal static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath))
                is { Size: >= 14 and <= 36, Speed: >= 0.5 and <= 2 } saved)
                return saved;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            StageLog.Write($"Settings unavailable: {error.Message}");
        }
        return new();
    }

    internal void Save(Settings previous)
    {
        Directory.CreateDirectory(Folder);
        var temp = Path.Combine(Folder, Path.GetRandomFileName());
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            if (Startup != previous.Startup)
                LoginTask.Apply(Startup);
            try { File.Move(temp, FilePath, true); }
            catch
            {
                if (Startup != previous.Startup)
                    LoginTask.Apply(previous.Startup);
                throw;
            }
        }
        finally { File.Delete(temp); }
    }
}

internal static class LoginTask
{
    internal static void Apply(bool enabled)
    {
        // Only bundled builds can be installed by copying the executable alone.
#pragma warning disable IL3000
        if (enabled && typeof(LoginTask).Assembly.Location.Length != 0)
            throw new InvalidOperationException("测试版不支持安装登录任务，请使用单文件发布版。");
#pragma warning restore IL3000
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User!.Value;
        var name = $"EtherTap-{sid}";
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!;
        service.Connect();
        dynamic folder = service.GetFolder(@"\");
        if (!enabled)
        {
            try { folder.DeleteTask(name, 0); }
            catch (Exception exception) when (exception.HResult == unchecked((int)0x80070002)) { }
            return;
        }

        // The elevated action must not point to a user-writable download directory.
        var directory = Directory.CreateDirectory(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), name));
        if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("启动目录不能是链接");
        var installed = Path.Combine(directory.FullName, "EtherTap.exe");
        if (!string.Equals(installed, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
        {
            var pending = Path.Combine(directory.FullName, Path.GetRandomFileName());
            try
            {
                File.Copy(Environment.ProcessPath!, pending);
                File.Move(pending, installed, true);
            }
            finally { File.Delete(pending); }
        }
        dynamic task = service.NewTask(0);
        task.Principal.UserId = sid;
        task.Principal.LogonType = 3; // Interactive token
        task.Principal.RunLevel = 1; // Highest available
        task.Settings.ExecutionTimeLimit = "PT0S";
        task.Settings.DisallowStartIfOnBatteries = false;
        task.Settings.StopIfGoingOnBatteries = false;
        task.Triggers.Create(9).UserId = sid;
        task.Actions.Create(0).Path = installed;
        folder.RegisterTaskDefinition(name, task, 6, sid, null, 3);
    }
}
