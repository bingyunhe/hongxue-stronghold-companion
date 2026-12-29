using HongxueCompanion.Core.Services;
using Signature = HongxueCompanion.Core.Services.PortableSignatureVerifier.Signature;

namespace HongxueCompanion.Tests.Services;

public sealed class PortableSignatureVerifierTests : IDisposable
{
    private const string Main = "app/HongxueCompanion.exe";
    private const string Core = "app/HongxueCompanion.Core.dll";
    private static readonly Signature Release = new(0, "Publisher", "Release CA");
    private static readonly Signature Unsigned = new(PortableSignatureVerifier.NoSignature, "", "");
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    private readonly string _installed;
    private readonly string _source;

    private static readonly string[] Targets =
    [
        "HongxueCompanion.exe", Main, "app/HongxueCompanion.dll", Core,
        "app/HongxueCompanion.CaptureHelper.exe", "app/HongxueCompanion.CaptureHelper.dll"
    ];

    public static TheoryData<string> Files => new(Targets);

    public PortableSignatureVerifierTests()
    {
        _installed = _root.CreateSubdirectory("installed").FullName;
        _source = _root.CreateSubdirectory("source").FullName;
        Directory.CreateDirectory(Path.Combine(_installed, "app"));
        Directory.CreateDirectory(Path.Combine(_source, "app"));
        File.WriteAllText(Path.Combine(_installed, Core), "installed");
        foreach (var name in Targets)
            File.WriteAllText(Path.Combine(_source, name), "staged");
    }

    public void Dispose() => _root.Delete(true);

    [Theory]
    [MemberData(nameof(Files))]
    public void SignedCoreRequiresEveryFileToExistAndBeSigned(string name)
    {
        var target = Path.Combine(_source, name);
        var verifier = new PortableSignatureVerifier(path => path == target ? Unsigned : Release);
        Assert.Contains(name, verifier.CheckUpdate(_installed, _source, Main));
        File.Delete(target);
        Assert.Contains(name, verifier.CheckUpdate(_installed, _source, Main));
    }

    [Theory]
    [InlineData("Publisher", "Release CA", true)]
    [InlineData("Publisher Other", "Release CA", false)]
    [InlineData("Publisher", "Other Release CA", false)]
    public void PublisherAndIssuerMustMatchExactlyOnAllSixFiles(string subject, string issuer, bool accepted)
    {
        var checkedFiles = new List<string>();
        var verifier = new PortableSignatureVerifier(path =>
        {
            if (path == Path.Combine(_installed, Core)) return new(0, "Old Publisher", "Old CA");
            checkedFiles.Add(Path.GetRelativePath(_source, path).Replace('\\', '/'));
            return path == Path.Combine(_source, Core) ? new(0, subject, issuer) : Release;
        }, "Publisher", "Release CA");
        File.WriteAllText(Path.Combine(_source, "app", "third-party.dll"), "dependency");

        var error = verifier.CheckUpdate(_installed, _source, Main);
        if (!accepted)
        {
            Assert.Contains("签名主体或签发方不匹配", error);
            Assert.Contains(Core, error);
            return;
        }
        Assert.Null(error);
        Assert.Equal(Targets.Order(), checkedFiles.Order());
    }

    [Theory]
    [InlineData("TEST Publisher", "CA")]
    [InlineData("Publisher", "test CA")]
    public void ReleaseRejectsTestSignatures(string subject, string issuer)
    {
        var verifier = new PortableSignatureVerifier(path =>
            path == Path.Combine(_source, Main) ? new(0, subject, issuer) : Release);
        Assert.Contains(Main, verifier.CheckUpdate(_installed, _source, Main));
    }

    [Theory]
    [InlineData(unchecked((int)0x80096010))] // TRUST_E_BAD_DIGEST
    [InlineData(unchecked((int)0x800B0109))] // CERT_E_UNTRUSTEDROOT
    [InlineData(unchecked((int)0x800B0101))] // CERT_E_EXPIRED
    [InlineData(PortableSignatureVerifier.NoSignature)] // 文件签名读取错误
    public void UnsignedInstallationStillRejectsInvalidSignatures(int status)
    {
        var verifier = new PortableSignatureVerifier(path =>
            path == Path.Combine(_source, Core) ? new(status, "Test", "Test CA", 5) : Unsigned);
        Assert.Contains(Core, verifier.CheckUpdate(_installed, _source, Main));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(unchecked((int)0x800B0109))]
    public void TestInstallationCanUseUnsignedPackages(int status)
    {
        var verifier = new PortableSignatureVerifier(path =>
            path == Path.Combine(_installed, Core) ? new(status, "Publisher", "Test CA") : Unsigned);
        Assert.Null(verifier.CheckUpdate(_installed, _source, Main));
    }

    [Fact]
    public void SignedInstallationCannotLaunchAnUnsignedLegacyEntryPoint()
    {
        var verifier = new PortableSignatureVerifier(_ => Release);
        Assert.Contains("启动程序", verifier.CheckUpdate(_installed, _source, "ASPAssistant.App.exe"));
    }

    [Fact]
    public void VerificationFailureDoesNotExposePathsOrAllowUnsignedFallback()
    {
        var verifier = new PortableSignatureVerifier(path => throw new IOException(path));
        var error = verifier.CheckUpdate(_installed, _source, Main);
        Assert.Contains("无法校验数字签名", error);
        Assert.DoesNotContain(_root.FullName, error);
    }

    [Fact]
    public void OfflineVerifierRecognizesUnsignedBuild()
    {
        var result = PortableSignatureVerifier.Default.ReadIfPresent(typeof(UpdateService).Assembly.Location);
        Assert.True(result?.IsUnsigned, $"WinVerifyTrust: {result?.Status:X8}, LastError: {result?.LastError:X8}");
    }
}
