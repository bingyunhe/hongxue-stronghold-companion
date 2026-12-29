using System.IO.Compression;
using System.Text.Json;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.Services.PassiveCapture;

namespace HongxueCompanion.Tests.Data;

[Collection("Application logging")]
public sealed class CrashReportStoreTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("crash-");
    private string PathOnDisk => Path.Combine(root.FullName, "data", "last-crash.json");
    public void Dispose() => root.Delete(true);

    private sealed class TestException(string message) : Exception(message)
    {
        public override string StackTrace => "at Diagnostic.Run() in D:\\synthetic-local\\code.cs:line 1\n" + new string('栈', 30000);
    }

    [Fact]
    public void RedactsBeforeAtomicWriteAndAgainOnRead()
    {
        var settings = new SettingsManager(root.FullName);
        var error = new TestException("at " + Environment.UserName + "\nToken: synthetic-secret\n" +
            "Cookie: synthetic-secret\nCDK=synthetic-secret\n访问Token：synthetic-secret\nsocks5://a:synthetic-secret@proxy\n" +
            "C:\\Users\\synthetic-local\\file\n" + new string('字', 50000));
        var saved = CrashReportStore.TrySave(root.FullName, error, "AppDomain", false);
        Assert.NotNull(saved);
        Assert.False(WhatsNewStateStore.HasExistingProfile(settings));
        Assert.InRange(new FileInfo(PathOnDisk).Length, 1, 16384);
        var raw = JsonSerializer.Deserialize<CrashReport>(File.ReadAllText(PathOnDisk))!;
        Assert.Equal(saved, raw);
        Assert.Equal("Startup", raw.Stage);
        Assert.DoesNotContain("synthetic-", raw.Message + raw.StackTrace);
        Assert.DoesNotContain(Environment.UserName, raw.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Diagnostic.Run", raw.StackTrace);
        Assert.Equal(raw, CrashReportStore.TryRead(root.FullName));
        File.WriteAllText(PathOnDisk, JsonSerializer.Serialize(raw with { Message = "Token=synthetic-private" }));
        Assert.DoesNotContain("synthetic-", CrashReportStore.TryRead(root.FullName)!.Message);
        var current = CrashReportStore.TrySave(root.FullName, new Exception("second"), "Dispatcher", true);
        Assert.Equal("Runtime", current!.Stage);
        Assert.False(CrashReportStore.TryClear(root.FullName, raw));
        Assert.Equal(current, CrashReportStore.TryRead(root.FullName));
        Assert.Empty(Directory.GetFiles(settings.DataDirectory, "*.tmp"));
    }

    [Fact]
    public void InvalidOrInaccessibleStorageNeverThrows()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathOnDisk)!);
        foreach (var text in new[] { "{", "null", "{}", new string('a', 16385) })
        {
            File.WriteAllText(PathOnDisk, text);
            Assert.Null(CrashReportStore.TryRead(root.FullName));
        }
        Assert.Null(CrashReportStore.TrySave(PathOnDisk, new Exception(), "Dispatcher", true));
        Assert.Null(CrashReportStore.TryRead("\0"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlySuccessfulExportConsumesTheDisplayedCrash(bool batch)
    {
        var saved = CrashReportStore.TrySave(root.FullName, new Exception("CDK=synthetic-secret"), "Dispatcher", true);
        Assert.NotNull(saved);
        var report = FeedbackReport.Prepare(profileDirectory: root.FullName);
        var preview = report.PreviewSummary("程序报错", saved.Summary, "");
        Assert.Contains("崩溃摘要（已脱敏）", preview);
        Assert.Contains("Dispatcher / Runtime", preview);
        Assert.Contains("本机环境自检", preview);
        Assert.DoesNotContain("synthetic-secret", preview);
        Assert.DoesNotContain(root.FullName, preview);
        var output = Path.Combine(root.FullName, "feedback.zip");
        File.WriteAllText(output, "existing");
        Assert.Throws<IOException>(() => report.Export(output, "程序报错", saved.Summary, "", false));
        Assert.Equal(saved, CrashReportStore.TryRead(root.FullName));
        output = Path.Combine(root.FullName, "new.zip");
        report.Export(output, "程序报错", saved.Summary, "", false, batch ? [] : null);
        Assert.False(File.Exists(PathOnDisk));
        using var zip = ZipFile.OpenRead(output);
        using var reader = new StreamReader(zip.GetEntry("反馈说明.txt")!.Open());
        var contents = reader.ReadToEnd();
        Assert.Contains(report.Diagnostics, contents);
        Assert.DoesNotContain("synthetic-secret", contents);
    }
}

[Collection("Application logging")]
public sealed class ProfileLayoutRecoveryTests
{
    [Theory]
    [InlineData("run-timelines", "null")]
    [InlineData("run-timelines", "[{\"Rounds\":[null]}]")]
    [InlineData("run-timeline-draft", "{}")]
    [InlineData("skland-history", "{\"Accounts\":{\"broken\":[null]}}")]
    [InlineData("custom-operators", "[{}]")]
    public async Task CorruptionIsPreservedAndReadAsEmpty(string stem, string invalid)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var settings = new SettingsManager(root.FullName);
            var path = Path.Combine(settings.DataDirectory, stem + ".json");
            var timeline = new LocalRunTimelineStore(settings.DataDirectory);
            foreach (var input in new[] { invalid, "{" })
            {
                File.WriteAllText(path, input);
                switch (stem)
                {
                    case "run-timelines": Assert.Empty(timeline.Read()); break;
                    case "run-timeline-draft": Assert.Null(timeline.ReadDraft()); break;
                    case "skland-history": Assert.Empty(new SklandHistoryCache(path).Read(null)); break;
                    default: Assert.Empty(await settings.LoadCustomRosterAsync()); break;
                }
                Assert.False(File.Exists(path));
                var backup = Assert.Single(Directory.GetFiles(Path.Combine(root.FullName, "backups")),
                    f => File.ReadAllText(f) == input);
                Assert.Matches($@"^{stem}\.corrupt-\d{{8}}-\d{{9}}\.bak$", Path.GetFileName(backup));
                Assert.True(ProfileLayout.IsCorruptBackup(Path.GetFileName(backup)));
            }
            Assert.Empty(Directory.GetFiles(settings.DataDirectory, "*.tmp"));
        }
        finally { root.Delete(true); }
    }
}
