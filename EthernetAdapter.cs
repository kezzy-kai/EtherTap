using System.Diagnostics;
using System.Management;
using System.Security.Principal;

namespace EtherTap;

internal record AdapterState(bool? Enabled, string Detail, string? Error = null, bool Disconnected = false);

internal sealed class EthernetAdapter(Guid? requested)
{
    private const string Scope = @"root\StandardCimv2";
    private static readonly string[] Excluded =
    [
        "virtual", "VMware", "Tailscale", "ZeroTier", "Bluetooth", "VPN", "RNDIS",
        "Remote NDIS", "RemoteNDIS", "Hyper-V", "TAP-Windows", "Wintun", "USB tether"
    ];

    private readonly SemaphoreSlim gate = new(1, 1);
    private Guid? target = requested;
    private string? deviceId;

    internal Task<AdapterState> ReadAsync() => RunAsync(null);
    internal Task<AdapterState> SetAsync(bool enabled) => RunAsync(enabled);

    private async Task<AdapterState> RunAsync(bool? desired)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var token = timeout.Token;
        try
        {
            await gate.WaitAsync(token).ConfigureAwait(false);
            // A blocked WMI call retains the gate until it actually returns.
            var work = Task.Run(() =>
            {
                try { return Execute(desired, token); }
                finally { gate.Release(); }
            });
            return await work.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new(null, "等待系统响应", "网卡操作超时，请重新检测");
        }
        catch (Exception error)
        {
            StageLog.Write($"Adapter error: {error.GetType().Name} 0x{error.HResult:X8} {error.Message}");
            var denied = error is UnauthorizedAccessException or ManagementException { ErrorCode: ManagementStatus.AccessDenied };
            return new(null, "无法确认网卡状态", denied ? "需要管理员权限" : "网卡查询失败，请重试");
        }
    }

    private AdapterState Execute(bool? desired, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var current = Query(desired, token);
        if (desired is null || current.Enabled is null || current.Error != null)
            return current;

        // The method result alone cannot confirm the change. Reopen the device by GUID.
        var elapsed = Stopwatch.StartNew();
        do
        {
            token.ThrowIfCancellationRequested();
            try
            {
                current = Query(null, token);
                if (current.Enabled == desired)
                    return current;
            }
            catch (ManagementException error)
            {
                StageLog.Write($"Verification unavailable: {error.ErrorCode}");
            }
            Thread.Sleep(350);
        } while (elapsed.Elapsed < TimeSpan.FromSeconds(6));
        return current with { Error = "未能验证网卡切换，请重试" };
    }

    private AdapterState Query(bool? desired, CancellationToken token)
    {
        var filter = "InterfaceType = 6 AND HardwareInterface = TRUE AND Virtual = FALSE AND Hidden = FALSE";
        if (target.HasValue)
            filter += $" AND InterfaceGuid = '{target.Value:B}'";
        using var search = new ManagementObjectSearcher(Scope, $"SELECT * FROM MSFT_NetAdapter WHERE {filter}");
        using var rows = search.Get();
        var matches = new List<ManagementObject>();
        try
        {
            foreach (ManagementObject row in rows)
            {
                if (IsPhysicalPort(row))
                    matches.Add(row);
                else
                    row.Dispose();
            }
            if (matches.Count == 0)
                return new(null, "请检查设备", "未找到目标物理以太网卡", Disconnected: true);

            var port = matches.Count == 1 ? matches[0] : matches.SingleOrDefault(row => (string)row["Name"] == "以太网");
            if (port == null)
                return new(null, "请用 --adapter 指定 GUID", "检测到多个物理以太网口");

            var id = Guid.Parse((string)port["InterfaceGuid"]);
            var pnp = (string)port["PnPDeviceID"];
            if ((target != null && target != id) || (deviceId != null && deviceId != pnp))
                return new(null, "请重新选择设备", "网卡身份发生变化");
            if (deviceId == null)
                StageLog.Write($"Target={id:B} {port["InterfaceDescription"]}");
            target = id;
            deviceId = pnp;

            bool? enabled = Convert.ToInt32(port["InterfaceAdminStatus"]) switch
            {
                1 => true,
                2 => false,
                _ => null
            };
            // Link negotiation can lag behind a successful enable by several seconds.
            var state = new AdapterState(enabled, (string)port["Name"],
                Disconnected: enabled == true && Convert.ToInt32(port["MediaConnectState"]) == 2);
            if (enabled is null)
                return state with { Error = "管理状态未知，请重试" };
            if (desired is null || desired == enabled)
                return state;

            using var identity = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                return state with { Error = "需要管理员权限" };
            token.ThrowIfCancellationRequested();
            var method = desired.Value ? "Enable" : "Disable";
            StageLog.Write($"Target={id:B} {port["InterfaceDescription"]} Enabled={enabled} Requested={desired}");
            using var result = port.InvokeMethod(method, null, new InvokeMethodOptions
            {
                Timeout = TimeSpan.FromSeconds(5)
            });
            StageLog.Write($"{method} returned {result?["ReturnValue"]}.");
            return state;
        }
        finally
        {
            foreach (var row in matches)
                row.Dispose();
        }
    }

    internal static List<Port> Ports()
    {
        using var search = new ManagementObjectSearcher(Scope, "SELECT * FROM MSFT_NetAdapter WHERE InterfaceType = 6 AND HardwareInterface = TRUE AND Virtual = FALSE AND Hidden = FALSE");
        using var rows = search.Get();
        var ports = new List<Port>();
        foreach (ManagementObject row in rows)
        {
            using (row)
            {
                if (IsPhysicalPort(row))
                    ports.Add(new Port(Guid.Parse((string)row["InterfaceGuid"]), $"{row["Name"]} · {row["InterfaceDescription"]}"));
            }
        }
        return ports;
    }

    private static bool IsPhysicalPort(ManagementObject row)
    {
        if (row["PnPDeviceID"] is not string pnp || row["InterfaceDescription"] is not string description
            || !Guid.TryParse(row["InterfaceGuid"] as string, out _)
            || Excluded.Any(term => description.Contains(term, StringComparison.OrdinalIgnoreCase)))
            return false;

        if (!pnp.StartsWith(@"PCI\VEN_", StringComparison.OrdinalIgnoreCase)
            && !pnp.StartsWith(@"USB\VID_", StringComparison.OrdinalIgnoreCase))
            return false;

        using var device = new ManagementObject(new ManagementScope(@"root\cimv2"), new ManagementPath(
            $"Win32_PnPEntity.DeviceID=\"{pnp.Replace("\\", "\\\\")}\""), null);
        if (device["HardwareID"] is not string[] ids || ids.Length == 0)
            return false;
        var compatible = device["CompatibleID"] as string[] ?? [];
        return !ids.Concat(compatible).Any(value =>
            value.Contains("RNDIS", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith(@"USB\Class_E0&SubClass_01&Prot_03", StringComparison.OrdinalIgnoreCase));
    }
}
