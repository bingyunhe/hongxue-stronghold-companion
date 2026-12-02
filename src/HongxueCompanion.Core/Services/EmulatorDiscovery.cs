using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using HongxueCompanion.Core.Models;
using MaaFramework.Binding;

namespace HongxueCompanion.Core.Services;

public sealed record TcpListenerOwner(string Address, int Port, int ProcessId);
internal abstract record EmulatorCaptureConfig;
internal sealed record MuMuCaptureConfig(string Path, int Index, string? LibraryPath) : EmulatorCaptureConfig;
internal sealed record LDPlayerCaptureConfig(string Path, int Index, int Pid, string LibraryPath) : EmulatorCaptureConfig;

public static class EmulatorDiscovery
{
    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int tableClass, uint reserved);

    public static IReadOnlyList<AdbDeviceInfo> FindDevices(string customAdbPath)
    {
        using var found = MaaToolkit.Shared.AdbDevice.Find();
        var devices = found.Select(Copy).ToList();
        if (File.Exists(customAdbPath) && devices.All(d => !SamePath(d.AdbPath, customAdbPath)))
        {
            using var custom = MaaToolkit.Shared.AdbDevice.Find(customAdbPath);
            devices.AddRange(custom.Select(Copy));
        }
        var listeners = ReadTcpListeners();
        for (var i = 0; i < devices.Count; i++)
        {
            var device = devices[i];
            using var config = JsonDocument.Parse(device.Config);
            if (!TryGetLDPlayerExtras(config.RootElement, out var ld) || !TryGetLDPlayerPid(ld, out var pid)) continue;
            var serial = ResolveLdAddress(device.AdbSerial, pid, listeners);
            if (serial == device.AdbSerial) continue;
            AdbGameScreens.Run(device.AdbPath, ["connect", serial]);
            devices[i] = new(device.Name, device.AdbPath, serial, device.ScreencapMethods,
                device.InputMethods, device.Config, device.AgentPath);
        }
        return devices.DistinctBy(d => d.AdbSerial, StringComparer.Ordinal).ToList();
    }

    private static AdbDeviceInfo Copy(AdbDeviceInfo device)
        => new(device.Name, device.AdbPath, device.AdbSerial, device.ScreencapMethods, device.InputMethods, device.Config, device.AgentPath);

    private static bool SamePath(string left, string right)
        => string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);

    internal static MuMuCaptureConfig? FindMuMuCaptureConfig(string adbPath, string serial, out string reason)
    {
        try
        {
            using var devices = MaaToolkit.Shared.AdbDevice.Find();
            return ResolveMuMuCaptureConfig(devices, adbPath, serial, out reason);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("AdbCapture", $"查找 MuMu 实例信息失败：{ex.Message}");
            reason = "无法读取 MuMu 实例信息";
            return null;
        }
    }

    internal static MuMuCaptureConfig? ResolveMuMuCaptureConfig(IEnumerable<AdbDeviceInfo> devices,
        string adbPath, string serial, out string reason)
    {
        var matches = devices.Where(device => device.AdbSerial == serial && SamePath(device.AdbPath, adbPath)).ToList();
        if (matches.Count != 1)
        {
            reason = matches.Count == 0 ? "未发现对应的 MuMu 实例信息" : "无法唯一确认 MuMu 实例";
            return null;
        }

        using var config = JsonDocument.Parse(matches[0].Config);
        reason = "设备发现未提供完整的 MuMu 实例信息";
        if (config.RootElement.ValueKind != JsonValueKind.Object ||
            !config.RootElement.TryGetProperty("extras", out var extras) || extras.ValueKind != JsonValueKind.Object ||
            !extras.TryGetProperty("mumu", out var mumu) || mumu.ValueKind != JsonValueKind.Object ||
            !mumu.TryGetProperty("enable", out var enabled) || enabled.ValueKind != JsonValueKind.True ||
            !mumu.TryGetProperty("path", out var installation) || installation.ValueKind != JsonValueKind.String ||
            !mumu.TryGetProperty("index", out var id) || id.ValueKind != JsonValueKind.Number ||
            !id.TryGetInt32(out var index) || index < 0) return null;

        var path = installation.GetString()!;
        reason = "MuMu 安装路径不可用";
        if (!Path.IsPathFullyQualified(path) || !Directory.Exists(path)) return null;

        string? library = null;
        if (mumu.TryGetProperty("lib", out var configured))
        {
            reason = "MuMu 截图库路径无效";
            if (configured.ValueKind != JsonValueKind.String) return null;
            library = configured.GetString();
            if (!string.IsNullOrEmpty(library) && (!Path.IsPathFullyQualified(library) || !File.Exists(library))) return null;
        }
        if (string.IsNullOrEmpty(library))
        {
            reason = "未找到 MuMu 截图库";
            string[] directories = ["nx_device/15.0/shell/sdk", "nx_device/12.0/shell/sdk", "nx_main/sdk", "shell/sdk"];
            library = directories.Select(directory => Path.GetFullPath(Path.Combine(path, directory, "external_renderer_ipc.dll")))
                .FirstOrDefault(File.Exists);
            if (library is null) return null;
        }
        reason = "";
        // Bundled MaaFramework only searches the legacy directories when lib is omitted.
        return new(path, index, library);
    }

    internal static LDPlayerCaptureConfig? FindLDPlayerCaptureConfig(string adbPath, string serial, out string reason)
    {
        try
        {
            using var devices = MaaToolkit.Shared.AdbDevice.Find();
            var listeners = serial.StartsWith("127.0.0.2:", StringComparison.Ordinal) ? ReadTcpListeners() : null;
            return ResolveLDPlayerCaptureConfig(devices, adbPath, serial, out reason, listeners);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("AdbCapture", $"查找雷电实例信息失败：{ex.Message}");
            reason = "无法读取雷电实例信息";
            return null;
        }
    }

    internal static LDPlayerCaptureConfig? ResolveLDPlayerCaptureConfig(IEnumerable<AdbDeviceInfo> devices,
        string adbPath, string serial, out string reason, IReadOnlyList<TcpListenerOwner>? listeners = null)
    {
        var matched = false;
        JsonElement extras = default;
        foreach (var device in devices)
        {
            if ((device.AdbSerial != serial && listeners is null) || !SamePath(device.AdbPath, adbPath)) continue;
            using var config = JsonDocument.Parse(device.Config);
            TryGetLDPlayerExtras(config.RootElement, out var ld);
            if (device.AdbSerial != serial && (listeners is null || !TryGetLDPlayerPid(ld, out var candidatePid)
                || ResolveLdAddress(device.AdbSerial, candidatePid, listeners) != serial)) continue;
            if (matched)
            {
                reason = "无法唯一确认雷电实例";
                return null;
            }
            matched = true;
            if (ld.ValueKind == JsonValueKind.Object) extras = ld.Clone();
        }

        reason = "未发现对应的雷电实例信息";
        if (!matched) return null;
        reason = "设备发现未启用雷电增强截图";
        if (extras.ValueKind != JsonValueKind.Object || !extras.TryGetProperty("enable", out var enabled)
            || enabled.ValueKind != JsonValueKind.True) return null;
        reason = "雷电实例编号无效";
        if (!extras.TryGetProperty("index", out var id) || id.ValueKind != JsonValueKind.Number
            || !id.TryGetInt32(out var index) || index < 0) return null;
        reason = "雷电实例进程编号无效";
        if (!TryGetLDPlayerPid(extras, out var pid)) return null;
        reason = "雷电安装路径不可用";
        if (!extras.TryGetProperty("path", out var installation) || installation.ValueKind != JsonValueKind.String
            || installation.GetString() is not { } path || !Path.IsPathFullyQualified(path) || !Directory.Exists(path)) return null;

        var library = Path.Combine(path, "ldopengl64.dll");
        if (extras.TryGetProperty("lib", out var configured))
        {
            reason = "雷电截图库路径无效";
            if (configured.ValueKind != JsonValueKind.String) return null;
            if (configured.GetString() is { Length: > 0 } explicitLibrary) library = explicitLibrary;
            if (!Path.IsPathFullyQualified(library)) return null;
        }
        reason = $"未找到雷电截图库 {Path.GetFileName(library)}";
        if (!File.Exists(library)) return null;
        reason = "";
        return new(path, index, pid, Path.GetFullPath(library));
    }

    private static bool TryGetLDPlayerExtras(JsonElement root, out JsonElement ld)
    {
        ld = default;
        return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("extras", out var extras)
            && extras.ValueKind == JsonValueKind.Object && extras.TryGetProperty("ld", out ld) && ld.ValueKind == JsonValueKind.Object;
    }

    private static bool TryGetLDPlayerPid(JsonElement ld, out int pid)
    {
        pid = 0;
        return ld.ValueKind == JsonValueKind.Object && ld.TryGetProperty("pid", out var process)
            && process.ValueKind == JsonValueKind.Number && process.TryGetInt32(out pid) && pid > 0;
    }

    public static EmulatorKind Kind(string name, string adbPath)
        => name.Contains("LDPlayer", StringComparison.OrdinalIgnoreCase) || adbPath.Contains("leidian", StringComparison.OrdinalIgnoreCase)
            || adbPath.Contains("LDPlayer", StringComparison.OrdinalIgnoreCase) ? EmulatorKind.LDPlayer
            : name.Contains("MuMu", StringComparison.OrdinalIgnoreCase) || adbPath.Contains("MuMu", StringComparison.OrdinalIgnoreCase)
                ? EmulatorKind.MuMu : EmulatorKind.Unknown;

    public static string ResolveLdAddress(string serial, int processId, IReadOnlyList<TcpListenerOwner> listeners)
    {
        if (!serial.StartsWith("emulator-", StringComparison.Ordinal) || !int.TryParse(serial[9..], out var consolePort)) return serial;
        var port = consolePort + 1;
        // MuMu's specific loopback binding wins over LDPlayer's wildcard binding on the same port.
        if (listeners.Any(l => l.Port == port && l.Address == "0.0.0.0" && l.ProcessId == processId)
            && listeners.Any(l => l.Port == port && l.Address == "127.0.0.1" && l.ProcessId != processId)
            && !listeners.Any(l => l.Port == port && l.Address == "127.0.0.2"))
            return $"127.0.0.2:{port}";
        return serial;
    }

    private static IReadOnlyList<TcpListenerOwner> ReadTcpListeners()
    {
        var size = 0;
        var error = GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2, 3, 0);
        while (error == 122)
        {
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                error = GetExtendedTcpTable(buffer, ref size, false, 2, 3, 0);
                if (error == 122) continue; // Listener rows may change between the size query and the copy.
                if (error != 0) throw new System.ComponentModel.Win32Exception((int)error);
                var result = new List<TcpListenerOwner>();
                for (var i = 0; i < Marshal.ReadInt32(buffer); i++)
                {
                    var row = buffer + 4 + i * 24;
                    var address = new IPAddress(BitConverter.GetBytes(Marshal.ReadInt32(row, 4))).ToString();
                    var port = (ushort)IPAddress.NetworkToHostOrder((short)Marshal.ReadInt32(row, 8));
                    result.Add(new(address, port, Marshal.ReadInt32(row, 20)));
                }
                return result;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        if (error != 0) throw new System.ComponentModel.Win32Exception((int)error);
        return [];
    }
}
