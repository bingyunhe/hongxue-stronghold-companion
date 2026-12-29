using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace HongxueCompanion.Core.Services;

internal sealed class PortableSignatureVerifier(Func<string, PortableSignatureVerifier.Signature> verify,
    string? expectedSubject = null, string? expectedIssuer = null)
{
    // 正式证书签发后填入 GetNameInfo(SimpleName) 返回的主体和签发方。
    internal static readonly PortableSignatureVerifier Default = new(VerifyAuthenticode, expectedSubject: null, expectedIssuer: null);

    private static readonly string[] SignedFiles =
    [
        "HongxueCompanion.exe",
        "app/HongxueCompanion.exe",
        "app/HongxueCompanion.dll",
        "app/HongxueCompanion.Core.dll",
        "app/HongxueCompanion.CaptureHelper.exe",
        "app/HongxueCompanion.CaptureHelper.dll"
    ];

    internal const int NoSignature = unchecked((int)0x800B0100); // TRUST_E_NOSIGNATURE

    internal readonly record struct Signature(int Status, string Subject, string Issuer, int LastError = NoSignature)
    {
        internal bool IsTest => Subject.Contains("Test", StringComparison.OrdinalIgnoreCase)
            || Issuer.Contains("Test", StringComparison.OrdinalIgnoreCase);

        // WinVerifyTrust 也可能在读取签名失败时返回 TRUST_E_NOSIGNATURE。
        internal bool IsUnsigned => Status == NoSignature && LastError is NoSignature
            or unchecked((int)0x800B0003) or unchecked((int)0x800B0001); // SUBJECT_FORM_UNKNOWN, PROVIDER_UNKNOWN
    }

    internal string? CheckUpdate(string appDir, string sourceDir, string executable)
    {
        try
        {
            // 当前正式签名不受新版证书约束影响，避免证书轮换时放宽要求。
            bool requireRelease = SignedFiles.Any(IsInstalledRelease)
                || IsInstalledRelease("HongxueCompanion.Core.dll") || IsInstalledRelease("HongxueCompanion.dll");
            foreach (var name in SignedFiles)
            {
                var signature = ReadIfPresent(Path.Combine(sourceDir, name));
                if (signature is null)
                {
                    if (requireRelease) return $"更新包缺少正式签名文件 {name}";
                    continue;
                }
                var file = signature.Value;
                if (file.Status != 0 && !file.IsUnsigned)
                    return $"更新包数字签名校验失败：{name}（0x{file.Status:X8}）";
                if (!requireRelease) continue;
                if (file.IsUnsigned || file.IsTest)
                    return $"更新包需要有效正式签名：{name}";
                if (expectedSubject is not null && file.Subject != expectedSubject ||
                    expectedIssuer is not null && file.Issuer != expectedIssuer)
                    return $"更新包签名主体或签发方不匹配：{name}";
            }

            // 旧布局还允许启动 ASPAssistant.App.exe，它不在签名范围内。
            if (requireRelease && !SignedFiles.Contains(executable))
                return "更新包启动程序不在正式签名范围内";
            return null;
        }
        catch (Exception ex) when (IsVerificationError(ex))
        {
            return $"无法校验数字签名（0x{ex.HResult:X8}）";
        }

        bool IsInstalledRelease(string name) =>
            ReadIfPresent(Path.Combine(appDir, name)) is { Status: 0, IsTest: false };
    }

    internal static bool IsVerificationError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or CryptographicException
            or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException;

    internal Signature? ReadIfPresent(string path)
    {
        FileStream file;
        try { file = File.OpenRead(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        using (file) return verify(path);
    }

    private static Signature VerifyAuthenticode(string path)
    {
        int status = Verify(path, out int lastError);
        if (status == NoSignature) return new(status, "", "", lastError);
        using var signer = X509Certificate.CreateFromSignedFile(path);
        using var certificate = new X509Certificate2(signer);
        return new(status, certificate.GetNameInfo(X509NameType.SimpleName, false),
            certificate.GetNameInfo(X509NameType.SimpleName, true));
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

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);

    private static int Verify(string path, out int lastError)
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
            int status = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            lastError = Marshal.GetLastPInvokeError();
            return status;
        }
        finally
        {
            Marshal.FreeCoTaskMem(data.File);
            Marshal.FreeCoTaskMem(info.Path);
        }
    }
}
