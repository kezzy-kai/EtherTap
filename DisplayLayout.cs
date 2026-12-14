using System.ComponentModel;
using System.Runtime.InteropServices;

namespace TapBar;

// Legacy CCD view, without QDC_VIRTUAL_MODE_AWARE, so each endpoint has one mode index.
internal sealed class DisplayLayout
{
    [StructLayout(LayoutKind.Sequential, Pack=4)]
    internal struct Route
    {
        public long Source;
        public uint SourceId, SourceMode, SourceStatus;
        public long Target;
        public uint TargetId, TargetMode, Technology, Rotation, Scaling, RateNumerator, RateDenominator,
            Scan, Available, TargetStatus, Flags;
        public bool Active => (Flags & 1) != 0;
        public bool Indirect => Technology is 16 or 17;
    }
    [StructLayout(LayoutKind.Sequential, Size=64)]
    private struct Mode { public uint Type; }
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode, Pack=4)]
    private struct DeviceName
    {
        public uint Type, Size;
        public long Adapter;
        public uint Id, Flags, Technology;
        public ushort Maker, Model;
        public uint Instance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=64)] public string Title;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=128)] public string Device;
    }

    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint count, out uint modes);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint count, [Out] Route[] paths, ref uint modes, [Out] Mode[] info, nint topology);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref DeviceName target);
    [DllImport("user32.dll")] private static extern int SetDisplayConfig(uint count, Route[] paths, uint size, Mode[]? modes, uint flags);

    internal sealed record Output(Route Path, string Title, string Name)
    {
        public bool Ours => Name.Contains("#PSCCDD", StringComparison.OrdinalIgnoreCase) &&
            Title.Contains("Parsec", StringComparison.OrdinalIgnoreCase);
        public bool Active => Path.Active;
        public bool Foreign => !Ours && (Path.Indirect || Name.Contains("#ZAK", StringComparison.OrdinalIgnoreCase)
            || Title.Contains("Zako", StringComparison.OrdinalIgnoreCase) || Title.Contains("GameViewer", StringComparison.OrdinalIgnoreCase) || Title.Contains("Virtual Display", StringComparison.OrdinalIgnoreCase));
        public override string ToString() => $"{(Active ? "*" : "-")} {Title} {Name.Split('#').ElementAtOrDefault(1)} tech={Path.Technology} {Path.SourceId}->{Path.TargetId}";
    }

    private readonly Route[] paths;
    private readonly Mode[] modes;
    internal Output[] Outputs { get; }
    internal bool Foreign => Outputs.Any(o => o.Foreign);
    internal Output[] Active => Outputs.Where(o => o.Active).ToArray();
    internal bool OnlyOurs => Active is [{ Ours: true }];
    internal string Summary => string.Join(" / ", Outputs.Select(x => x.ToString()));

    private DisplayLayout(Route[] routes, Mode[] info)
    {
        paths = routes;
        modes = info;
        var outputs = new List<Output>();
        foreach (var p in routes.Where(p => p.Active || p.Available != 0))
        {
            var d = new DeviceName { Type=2, Size=(uint)Marshal.SizeOf<DeviceName>(), Adapter=p.Target, Id=p.TargetId };
            int result = DisplayConfigGetDeviceInfo(ref d);
            if (result != 0)
            {
                if (p.Active) throw new Win32Exception(result);
                continue;
            }
            outputs.Add(new(p, d.Title, d.Device));
        }
        Outputs = outputs.GroupBy(o => (o.Path.Target, o.Path.TargetId)).Select(g => g.OrderByDescending(o => o.Active).First()).ToArray();
    }

    internal static DisplayLayout Read(bool all=false)
    {
        if (Marshal.SizeOf<Route>() != 72 || Marshal.SizeOf<DeviceName>() != 420)
            throw new PlatformNotSupportedException("显示路径结构不匹配。");
        uint flags = all ? 1u : 2u;
        for (int i=0; i<5; i++)
        {
            Check(GetDisplayConfigBufferSizes(flags, out var count, out var size));
            var routes = new Route[count];
            var info = new Mode[size];
            int error = QueryDisplayConfig(flags, ref count, routes, ref size, info, 0);
            if (error == 122) continue;
            Check(error);
            return new(routes[..(int)count], info[..(int)size]);
        }
        throw new InvalidOperationException("显示器正在变化，请稍后再试。");
    }

    private static void Check(int error)
    {
        if (error != 0) throw new Win32Exception(error);
    }

    private static void Apply(Route[] routes, Mode[]? info, bool validateOnly = false)
    {
        if (routes.Length == 0 || routes.Any(r => !r.Active)) throw new InvalidOperationException("拒绝空显示布局。");
        uint flags = 0x20 | (info == null ? 0x400u : 0u); // supplied configuration, no database save
        uint count = (uint)routes.Length, size = (uint)(info?.Length ?? 0);
        Check(SetDisplayConfig(count, routes, size, info, flags | 0x40));
        if (!validateOnly) Check(SetDisplayConfig(count, routes, size, info, flags | 0x80));
    }

    private static Route Automatic(Route p)
    {
        p.Flags = 1;
        p.SourceMode = p.TargetMode = uint.MaxValue;
        p.RateNumerator = p.RateDenominator = p.Scan = 0;
        return p;
    }

    internal void UseOnlyVirtual(bool validateOnly=false)
    {
        var targets = Outputs.Where(x => x.Ours).ToArray();
        if (targets.Length != 1 || Foreign)
            throw new InvalidOperationException("虚拟屏数量不符或其他串流屏正在使用。");
        Apply([Automatic(targets[0].Path)], null, validateOnly);
    }

    internal bool Matches(DisplayLayout original) =>
        Active.Length == original.Active.Length && original.Active.All(want => Active.Any(a =>
            a.Name == want.Name && a.Path.Source == want.Path.Source && a.Path.SourceId == want.Path.SourceId));
    internal void Restore()
    {
        if (Active.Length == 0 || Active.Any(o => o.Foreign || o.Ours))
            throw new InvalidOperationException("原布局包含其他虚拟屏。");
        Apply(paths, modes);
    }
}
