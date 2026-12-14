using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace TapBar;

// The Parsec VDA watchdog removes a leased screen if its owner stops sending updates.
// Wire format reference: https://github.com/nomi-san/parsec-vdd/blob/main/docs/VDD_LIBRARY_USAGE.md
internal sealed class VirtualMonitor : IDisposable
{
    private static readonly Guid Interface = new("00b41627-04c4-429e-a26e-0265cf50c8fa");
    private readonly SafeFileHandle handle;
    private readonly byte[] empty = new byte[32];
    private readonly ManualResetEvent stop = new(false);
    private readonly Thread pulse;
    private int slot = -1;
    private bool closed;
    internal volatile bool Lost;

    [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)]
    private static extern int CM_Get_Device_Interface_List_SizeW(out uint length, in Guid id, string? device, uint flags);
    [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)]
    private static extern int CM_Get_Device_Interface_ListW(in Guid id, string? device, [Out] char[] list, uint length, uint flags);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError=true)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint code, byte[] input, int size, out int result, int capacity, out uint returned, nint overlapped);

    internal static string Device()
    {
        if (CM_Get_Device_Interface_List_SizeW(out var size, Interface, null, 0) == 0 && size is > 1 and < 65536)
        {
            var data = new char[size];
            if (CM_Get_Device_Interface_ListW(Interface, null, data, size, 0) == 0)
            {
                var paths = new string(data).Split('\0', StringSplitOptions.RemoveEmptyEntries);
                if (paths.Length == 1 && paths[0].StartsWith(@"\\?\ROOT#DISPLAY#", StringComparison.OrdinalIgnoreCase))
                    return paths[0];
            }
        }
        throw new InvalidOperationException("找不到唯一可用的 Parsec 虚拟显示适配器。请检查设备管理器。");
    }

    private int Send(uint command, byte[]? data = null)
    {
        if (!DeviceIoControl(handle, command, data ?? empty, 32, out var value, 4, out var length, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if (command == 0x22E004 && length != 4) throw new IOException("未获取虚拟屏编号。");
        return value;
    }

    internal VirtualMonitor()
    {
        handle = CreateFileW(Device(), 0xC0000000, 3, 0, 3, 0, 0);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        pulse = new Thread(KeepAlive) { IsBackground = true, Name = "ScreenTap VDD" };
        try
        {
            slot = Send(0x22E004);
            if (slot is < 0 or > 7) throw new IOException("虚拟显示器创建失败。");
            pulse.Start();
            StageLog.Write($"ScreenTap opened Parsec slot {slot}");
        }
        catch { Dispose(); throw; }
    }

    private void KeepAlive()
    {
        try
        {
            do { Send(0x22A00C); } while (!stop.WaitOne(80));
        }
        catch (Exception e) { Lost = true; StageLog.Write($"VDD update failed: {e.Message}"); }
    }

    public void Dispose()
    {
        if (closed) return;
        closed = true;
        stop.Set();
        if (pulse.IsAlive && !pulse.Join(600)) { handle.Dispose(); return; }
        try
        {
            if (!Lost && slot is >= 0 and < 8)
            {
                var input = new byte[32];
                input[1] = (byte)slot;
                Send(0x22A008, input);
                StageLog.Write($"ScreenTap released Parsec slot {slot}");
            }
        }
        catch (Exception e) { StageLog.Write($"VDD removal: {e.Message}"); }
        finally { handle.Dispose(); stop.Dispose(); }
    }
}
