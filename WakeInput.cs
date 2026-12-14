using System.Runtime.InteropServices;
using System.Text;

namespace TapBar;

// Track separate physical mice. A gap beyond the tolerance begins a new gesture.
internal sealed class MouseGesture
{
    private readonly Dictionary<nint, (long Start, long Last)> recent = new();
    internal bool Move(nint id, long now, int delay)
    {
        if (id == 0) return false;
        if (!recent.TryGetValue(id, out var old) || now - old.Last > Math.Min(180, delay / 2) || now < old.Last)
            old = (now, now);
        recent[id] = (old.Start, now);
        return now - old.Start >= delay;
    }
    internal void Reset() => recent.Clear();
}

internal sealed class WakeInput(nint host)
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Registration
    {
        public ushort Page, Usage;
        public uint Flags;
        public nint Window;
    }

    // RAWINPUTHEADER is 24 bytes in our x64 process.
    [StructLayout(LayoutKind.Explicit, Size=48)]
    private struct Packet
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public nint Device;
        [FieldOffset(24)] public ushort MouseFlags;
        [FieldOffset(28)] public ushort Buttons;
        [FieldOffset(36)] public int X;
        [FieldOffset(40)] public int Y;
        [FieldOffset(26)] public ushort KeyboardFlags;
        [FieldOffset(30)] public ushort Key;
    }

    [DllImport("user32.dll", SetLastError=true)]
    private static extern bool RegisterRawInputDevices(Registration[] devices, uint count, uint size);
    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(nint input, uint command, out Packet packet, ref uint size, uint header);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    private static extern uint GetRawInputDeviceInfoW(nint device, uint command, StringBuilder path, ref uint length);

    private readonly MouseGesture movement = new();
    private readonly Dictionary<nint,bool> sources = new();
    private bool listening;
    internal bool Listen(bool start)
    {
        if (listening == start) return true;
        Reset();
        Registration Device(ushort usage) => new() { Page=1, Usage=usage,
            Flags=start ? 0x2100u : 1u, Window=start ? host : 0 };
        if (!RegisterRawInputDevices([Device(2), Device(6)], 2, (uint)Marshal.SizeOf<Registration>()))
            return false;
        listening = start;
        return true;
    }
    internal void Reset()
    {
        movement.Reset();
        sources.Clear();
    }

    private bool IsLocal(nint device)
    {
        if (device == 0) return false;
        if (sources.TryGetValue(device, out bool accepted)) return accepted;
        uint length = 1024;
        var buffer = new StringBuilder((int)length);
        if (GetRawInputDeviceInfoW(device, 0x20000007, buffer, ref length) == uint.MaxValue)
            return false;
        string name = buffer.ToString().ToUpperInvariant();
        // Exclude synthetic inputs and unnamed remote devices. No keyboard data is stored.
        return sources[device] = name.StartsWith(@"\\?\HID#VID_") ||
            name.StartsWith(@"\\?\HID#{00001812-") || name.StartsWith(@"\\?\HID#FTCS") ||
            name.StartsWith(@"\\?\ACPI#");
    }

    internal bool ShouldWake(nint input, bool moveEnabled, int delay)
    {
        if (!listening || input == 0) return false;
        uint size = 48;
        uint received = GetRawInputData(input, 0x10000003, out var p, ref size, 24);
        if (received == uint.MaxValue || received < 40 || !IsLocal(p.Device)) return false;
        if (p.Type == 1)
        {
            // Leave Win+Alt+L to WM_HOTKEY; releasing the activation keys must not wake.
            if ((p.KeyboardFlags & 1) != 0 || p.Key is 0 or 0x10 or 0x11 or 0x12 or 0x4c or 0x5b or 0x5c or (>= 0xA0 and <= 0xA5) or 255) return false;
            StageLog.Write("ScreenTap input: local keyboard");
            return true;
        }
        if (p.Type != 0 || received < 48) return false;
        if ((p.Buttons & 0x155) != 0)
        {
            StageLog.Write("ScreenTap input: local click");
            return true;
        }
        if (!moveEnabled || (p.MouseFlags & 1) != 0 || (p.X == 0 && p.Y == 0)
            || !movement.Move(p.Device, Environment.TickCount64, delay)) return false;
        StageLog.Write($"ScreenTap input: mouse movement >= {delay} ms");
        return true;
    }
}
