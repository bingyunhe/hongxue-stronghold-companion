using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.Services.PassiveCapture;

namespace HongxueCompanion.Tests.Services;

public sealed class LocalEnvironmentCheckTests
{
    [Fact]
    public void UsesThePackagedMainAndLeavesNoProbeOrPersonalPaths()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var main = root.CreateSubdirectory("app").FullName;
            File.WriteAllText(Path.Combine(root.FullName, "update-layout.json"),
                """{"formatVersion":1,"executable":"app/HongxueCompanion.exe"}""");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "HongxueCompanion.exe"), Path.Combine(main, "HongxueCompanion.exe"));
            File.WriteAllText(Path.Combine(main, CaptureContract.Helper), "");
            var profile = root.CreateSubdirectory("profile").FullName;
            var checks = LocalEnvironmentCheck.Inspect(profile, main, true,
                new(true, new(CaptureState.Pc, 1, null, null, ViewOwnership.Own), false, false, 0));
            Assert.Contains("在位 · 管理员 · 已启用，已连接", checks);
            Assert.Contains("数字签名：未签名", checks);
            Assert.Contains("可写", checks);
            Assert.Contains("位于安装目录内", checks);
            Assert.DoesNotContain(root.FullName, checks);
            Assert.Empty(Directory.GetFiles(profile));
            var missing = LocalEnvironmentCheck.Inspect(Path.Combine(profile, "missing"), profile, false, null);
            Assert.Contains("缺失 · 普通权限", missing);
            Assert.Contains("校验异常", missing);
            Assert.Contains("不可写", missing);
            Assert.True(UpdateService.IsProfileIsolated(main + "-other", main));
            Assert.False(UpdateService.IsProfileIsolated(main, main));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void SignatureDistinguishesTestAndInvalidAndRedactsCertificateText()
    {
        Assert.Equal("有效 · Publisher（签发方：Issuer）", LocalEnvironmentCheck.DescribeSignature(0, "Publisher", "Issuer"));
        Assert.Contains("测试签名", LocalEnvironmentCheck.DescribeSignature(unchecked((int)0x800B0109), "Publisher", "Test CA"));
        var invalid = LocalEnvironmentCheck.DescribeSignature(1, "Test", @"C:\synthetic-path\issuer");
        Assert.Contains("校验异常", invalid);
        Assert.DoesNotContain("synthetic-path", invalid);
    }
}
