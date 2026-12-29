using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using HongxueCompanion.Core.Services.PassiveCapture;

namespace HongxueCompanion.Core.Services;

internal static class LocalEnvironmentCheck
{
    internal static string Inspect(string directory, string mainDirectory, bool administrator, PassiveCaptureSnapshot? passive)
    {
        var helper = File.Exists(Path.Combine(mainDirectory, CaptureContract.Helper)) ? "在位" : "缺失";
        var connection = passive switch
        {
            null => "状态未知",
            { Enabled: false } => "未启用",
            { Status.Receiving: true } => "已启用，已连接",
            { Status.HasTarget: true } => "已启用，已连接未收到数据",
            _ => "已启用，未连接"
        };
        var signature = Signature(Path.Combine(mainDirectory, "HongxueCompanion.exe"));
        return $"旁路组件：{helper} · {(administrator ? "管理员" : "普通权限")} · {connection}\n" +
            $"数字签名：{signature}\n配置目录：{Probe(directory)}　目录隔离：{Isolation(directory, mainDirectory)}";
    }

    private static string Probe(string directory)
    {
        try
        {
            using var file = new FileStream(Path.Combine(directory, $"{Guid.NewGuid():N}.tmp"),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            file.WriteByte(1);
            return "可写";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "不可写"; }
    }

    private static string Isolation(string directory, string mainDirectory)
    {
        try
        {
            var installation = UpdateService.ResolveInstallationDirectory(mainDirectory);
            return UpdateService.IsProfileIsolated(Path.GetFullPath(directory), installation) ? "已隔离" : "位于安装目录内";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        { return "检查异常"; }
    }

    internal static string Signature(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            int status = Verify(path);
            if (status == unchecked((int)0x800B0100)) return "未签名"; // TRUST_E_NOSIGNATURE
            using var signer = X509Certificate.CreateFromSignedFile(path);
            using var certificate = new X509Certificate2(signer);
            var subject = certificate.GetNameInfo(X509NameType.SimpleName, false);
            var issuer = certificate.GetNameInfo(X509NameType.SimpleName, true);
            return DescribeSignature(status, subject, issuer);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException
            or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        { return "校验异常"; }
    }

    internal static string DescribeSignature(int status, string subject, string issuer)
    {
        var test = subject.Contains("Test", StringComparison.OrdinalIgnoreCase)
            || issuer.Contains("Test", StringComparison.OrdinalIgnoreCase);
        var result = status == 0 ? test ? "测试签名" : "有效"
            : test && status == unchecked((int)0x800B0109) ? "测试签名（不受信任）" : "校验异常";
        return FeedbackReport.Sanitize($"{result} · {subject}（签发方：{issuer}）").ReplaceLineEndings(" ");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustFile
    {
        public uint Size;
        public IntPtr Path, Handle, KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public uint Size;
        public IntPtr Policy, Sip;
        public uint UIChoice, RevocationChecks, UnionChoice;
        public IntPtr File;
        public uint StateAction;
        public IntPtr State, Url;
        public uint Flags, Context;
        public IntPtr SignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);

    private static int Verify(string path)
    {
        var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
        var info = new TrustFile { Size = (uint)Marshal.SizeOf<TrustFile>() };
        var data = new TrustData
        {
            Size = (uint)Marshal.SizeOf<TrustData>(),
            UIChoice = 2, UnionChoice = 1, // WTD_UI_NONE, WTD_CHOICE_FILE
            Flags = 0x1000 | 0x10 // WTD_CACHE_ONLY_URL_RETRIEVAL | WTD_REVOCATION_CHECK_NONE
        };
        try
        {
            info.Path = Marshal.StringToCoTaskMemUni(path);
            data.File = Marshal.AllocCoTaskMem((int)info.Size);
            Marshal.StructureToPtr(info, data.File, false);
            return WinVerifyTrust(new IntPtr(-1), ref action, ref data);
        }
        finally
        {
            Marshal.FreeCoTaskMem(data.File);
            Marshal.FreeCoTaskMem(info.Path);
        }
    }
}
