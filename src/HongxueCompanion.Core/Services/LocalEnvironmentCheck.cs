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
            var signature = PortableSignatureVerifier.Default.ReadIfPresent(path);
            if (signature is not { } file) return "校验异常";
            if (file.Status == PortableSignatureVerifier.NoSignature) return "未签名";
            return DescribeSignature(file.Status, file.Subject, file.Issuer);
        }
        catch (Exception ex) when (PortableSignatureVerifier.IsVerificationError(ex))
        { return "校验异常"; }
    }

    internal static string DescribeSignature(int status, string subject, string issuer)
    {
        var test = new PortableSignatureVerifier.Signature(status, subject, issuer).IsTest;
        var result = status == 0 ? test ? "测试签名" : "有效"
            : test && status == unchecked((int)0x800B0109) ? "测试签名（不受信任）" : "校验异常";
        return FeedbackReport.Sanitize($"{result} · {subject}（签发方：{issuer}）").ReplaceLineEndings(" ");
    }
}
