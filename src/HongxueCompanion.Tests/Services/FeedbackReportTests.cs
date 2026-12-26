using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using HongxueCompanion.Core;
using HongxueCompanion.Core.GameModes.GarrisonProtocol;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.Services.PassiveCapture;
using FluentAssertions;
using Moq;

namespace HongxueCompanion.Tests.Services;

[Collection("Application logging")]
public sealed class FeedbackReportTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "feedback-" + Guid.NewGuid().ToString("N"));
    private readonly FieldInfo _logPath = typeof(AppLogger).GetField("_logFilePath", BindingFlags.NonPublic | BindingFlags.Static)!;
    private readonly FieldInfo _presence = typeof(AppLogger).GetField("_isGamePresent", BindingFlags.NonPublic | BindingFlags.Static)!;
    private readonly FieldInfo _snapshot = typeof(RecognitionDiagnostics).GetField("_latest", BindingFlags.NonPublic | BindingFlags.Static)!;
    private readonly object? _previousLog;
    private readonly object? _previousPresence;
    private readonly object? _previousSnapshot;
    public FeedbackReportTests()
    {
        _previousLog = _logPath.GetValue(null); _previousPresence = _presence.GetValue(null); _previousSnapshot = _snapshot.GetValue(null);
        _snapshot.SetValue(null, null);
        AppLogger.Initialize(_directory);
    }

    [Fact]
    public void OverlaySnapshotIsSanitizedAndSharedByPreviewAndExport()
    {
        FeedbackReport.Prepare().Environment.Should().NotContain("覆盖层状态");
        var overlay = new OverlaySnapshot(true, false, false, true, false,
            new(false, true, -120, 45, 800, 500, 1.25, @"游戏被遮挡 C:\Users\private\game", 3, 4, 2),
            ShopMarkerMode.Text, ShopMarkerAnchor.CardTopRight, 2);
        var report = FeedbackReport.Prepare(overlay);
        var preview = report.PreviewSummary("其他", "", "");
        preview.Should().Contain("覆盖层状态").And.Contain("棋盘覆盖层（游戏内显示）：开").And.Contain("推荐站位：关")
            .And.Contain("敌人路线覆盖层：关").And.Contain("隐藏助手时隐藏覆盖层：开").And.Contain("助手权限：普通权限")
            .And.Contain("窗口：已创建，IsVisible：否，Topmost：是").And.Contain("-120, 45, 800×500").And.Contain("DPI 缩放：125%")
            .And.Contain("游戏被遮挡 <本地路径>").And.Contain("商店追踪标记数：3，棋盘站位标记数：4，敌人路线条数：2")
            .And.Contain("商店追踪标记：文字，锚点：右上角，启用自定义规则数：2");
        var path = Path.Combine(_directory, "overlay.zip");
        report.Export(path, "其他", "测试", "", false);
        using var archive = ZipFile.OpenRead(path);
        using var reader = new StreamReader(archive.GetEntry("反馈说明.txt")!.Open());
        reader.ReadToEnd().Should().Contain(report.Environment).And.NotContain(@"C:\Users\private");
        FeedbackReport.Prepare(overlay with { IsAdministrator = true, Window = null, Mode = ShopMarkerMode.Icon }).Environment
            .Should().Contain("助手权限：管理员").And.Contain("窗口：未创建").And.Contain("商店追踪标记：图标");
    }

    [Fact]
    public void PassiveCaptureIsOptionalAndUsesOnlyTheCurrentStatusAndFilePresence()
    {
        Assert.DoesNotContain("旁路监听状态", FeedbackReport.Prepare().Environment);
        var store = new LocalRunTimelineStore(_directory);
        Assert.False(store.HasLocalTimeline);
        var off = new PassiveCaptureSnapshot(false, new(CaptureState.Off, 0, null, null, ViewOwnership.Unknown), store.HasLocalTimeline, store.HasLocalDraft, 0);
        FeedbackReport.Prepare(passive: off).Environment.Should().Contain("旁路监听状态：关（Off）")
            .And.Contain("摘要：未开启").And.Contain("回合：未知，阶段：未知").And.Contain("本地复盘文件：无")
            .And.Contain("本地草稿文件：无，整局波次计划：无");

        File.WriteAllText(Path.Combine(_directory, "run-timelines.json"), "timeline-content-marker");
        File.WriteAllText(Path.Combine(_directory, "run-timeline-draft.json"), "draft-content-marker");
        Assert.True(store.HasLocalTimeline);
        var status = new PassiveStatus(CaptureState.LoopbackPc, 17, 4, 3, ViewOwnership.Own);
        var report = FeedbackReport.Prepare(passive: new(true, status, store.HasLocalTimeline, store.HasLocalDraft, 14));
        report.Environment.Should().Contain("旁路监听状态：开（LoopbackPc）").And.Contain(status.Summary)
            .And.Contain("事件数：17，回合：4，阶段：3，视角：Own，本地复盘文件：有")
            .And.Contain("本地草稿文件：有，整局波次计划：有（14 回合）");
        Assert.Contains(report.Environment, report.PreviewSummary("其他", "", ""));
        var path = Path.Combine(_directory, "passive.zip");
        report.Export(path, "其他", "", "", false);
        using var zip = ZipFile.OpenRead(path);
        var entry = Assert.Single(zip.Entries);
        Assert.Equal("反馈说明.txt", entry.FullName);
        using var reader = new StreamReader(entry.Open());
        reader.ReadToEnd().Should().Contain(report.Environment).And.NotContain("timeline-content-marker").And.NotContain("draft-content-marker").And.NotContain(_directory);
    }

    [Fact]
    public void SamplePreviewAndBatchExportKeepSanitizedPassiveAndTimelineLogs()
    {
        var now = DateTimeOffset.Now;
        FieldFeedback.Save(_directory, Guid.NewGuid(), new(2, "棋盘", "测试", now, [new(now, "选中", [1])]));
        var sample = Assert.Single(FieldFeedback.LoadGames(_directory));
        File.AppendAllLines(AppLogger.LogFilePath!,
        [
            "[ShopLayout] source=passive-locked",
            @"[RecognitionSource] capability=shop from=Passive to=Visual trigger=Periodic reason=missing-diy C:\Users\hidden-marker\sample.png",
            "[PassiveCapture] backend=ETW state=Pc",
            @"[Timeline] 读取失败 C:\Users\hidden-marker\run-timelines.json",
            "[PassiveCapture] Authorization: Bearer hidden-marker",
            "[Timeline] uid=hidden-marker",
            "[PassiveCapture] cred: hidden-marker",
            "[Other] unrelated-marker",
            "[DeployOwnership] 其他对局"
        ]);
        var status = new PassiveStatus(CaptureState.Pc, 0, null, null, ViewOwnership.Unknown) { DataTimedOut = true };
        var report = FeedbackReport.Prepare(passive: new(true, status, false, false, 0)) with { Selected = sample };
        void Check(string text)
        {
            text.Should().Contain("[ShopLayout] source=passive-locked").And.Contain(status.Summary).And.Contain("[PassiveCapture] backend=ETW state=Pc")
                .And.Contain("[RecognitionSource] capability=shop from=Passive to=Visual trigger=Periodic reason=missing-diy <本地路径>")
                .And.Contain("[Timeline] 读取失败 <本地路径>").And.Contain("[PassiveCapture] Authorization: <已隐藏>")
                .And.NotContain("hidden-marker").And.NotContain("unrelated-marker");
        }
        Check(report.Preview("其他", "", ""));
        Check(report.PreviewSummary("其他", "", ""));
        var path = Path.Combine(_directory, "batch.zip");
        report.Export(path, "其他", "", "", false, sample.GameRecords);
        using var zip = ZipFile.OpenRead(path);
        Assert.Equal(["反馈说明.txt", "recognition.json"], zip.Entries.Select(e => e.Name));
        using var reader = new StreamReader(zip.GetEntry("反馈说明.txt")!.Open());
        var exported = reader.ReadToEnd();
        Check(exported);
        Assert.DoesNotContain("[DeployOwnership]", exported);
    }

    [Fact]
    public void BusinessFailuresAreRecordedWithoutGameAndRecognitionErrorsAreRateLimited()
    {
        AppLogger.SetGamePresenceCheck(static () => false);
        AppLogger.Warn("Lineup", "Import failed: local proxy refused 127.0.0.1:7890");
        AppLogger.Warn("Update", "Download failed");
        for (var i = 0; i < 100; i++) AppLogger.RecognitionFailure("FeedbackTest", "same-job", "job failed");
        var text = File.ReadAllText(AppLogger.LogFilePath!);
        text.Should().Contain("Import failed").And.Contain("Download failed");
        text.Split("[FeedbackTest]").Should().HaveCount(2);
    }

    [Theory]
    [InlineData("C:\\Users\\tester\\AppData\\file.json", "tester")]
    [InlineData("D:/private/source.cs:line 99", "private")]
    [InlineData("https://example.com/api?token=sample-sensitive&user=abc", "sample-sensitive")]
    [InlineData("Authorization: Bearer sample-sensitive", "sample-sensitive")]
    [InlineData("Cookie: session=sample-sensitive", "sample-sensitive")]
    [InlineData("api_key=sample-sensitive", "sample-sensitive")]
    [InlineData("https://user:sample-sensitive@proxy.example:7890", "sample-sensitive")]
    public void PreviewRemovesLocalPathsCredentialsAndUrlParameters(string input, string hidden)
    {
        FeedbackReport.Sanitize(input).Should().NotContain(hidden);
        FeedbackReport.Sanitize("无法连接 127.0.0.1:7890").Should().Contain("127.0.0.1:7890");
        FeedbackReport.Sanitize("https://example.com/api?user=abc").Should().StartWith("https://example.com/api?");
    }

    [Fact]
    public void QuotedKeysAndMultipleSecretsAreHiddenFromPreviewAndExport()
    {
        const string source = "[RecognitionSource] capability=shop from=Passive to=Visual trigger=Periodic reason=missing-diy";
        var lines = new[] { "cookie", "password", "access_token", "authorization", "api_key", "secret", "cdk",
            "refresh_token", "set-cookie", "passwd", "cred", "token", "scanCode", "scanId", "uid" }
            .Select(key => $"{{\"{key}\": \"synthetic-marker-{key}\"}}");
        File.AppendAllLines(AppLogger.LogFilePath!, lines.Concat([
            "password=synthetic-marker-first api_key=synthetic-marker-last",
            """{"secret":"synthetic-marker-first","cookie":"synthetic-marker-last"}""",
            "'Authorization': synthetic-marker-single",
            "socks4a://synthetic-marker-user@proxy.example?mode=synthetic-marker-query",
            source
        ]));
        var report = FeedbackReport.Prepare();
        const string description = "Cookie: synthetic-marker-cookie password=synthetic-marker-password";
        var preview = report.Preview("其他", description, "");
        Assert.DoesNotContain("synthetic-marker", preview);
        Assert.Contains("Cookie: <已隐藏>", preview);
        Assert.Contains(source, preview);
        Assert.Equal(preview, report.PreviewSummary("其他", description, ""));
        var path = Path.Combine(_directory, "sanitized.zip");
        report.Export(path, "其他", description, "", false);
        using var zip = ZipFile.OpenRead(path);
        using var reader = new StreamReader(zip.GetEntry("反馈说明.txt")!.Open());
        Assert.Equal(preview, reader.ReadToEnd());
    }

    [Theory]
    [InlineData("http")]
    [InlineData("HTTPS")]
    [InlineData("socks4")]
    [InlineData("SoCkS4a")]
    [InlineData("socks5")]
    public void ProxyCredentialsAndQueriesAreHiddenWithoutChangingPlainUrls(string scheme)
    {
        var address = $"{scheme}://127.0.0.1:7897";
        Assert.Equal(address, FeedbackReport.Sanitize(address));
        const string plain = "http://127.0.0.1:7890 https://example.com/path/@public";
        Assert.Equal(plain, FeedbackReport.Sanitize(plain));
        Assert.Equal($"{address}?<参数已隐藏>", FeedbackReport.Sanitize($"{address}?mode=synthetic-query"));
        foreach (var user in new[] { "synthetic-user", "synthetic-user:synthetic-password" })
            Assert.Equal($"{scheme}://<已隐藏>@proxy.example:7897?<参数已隐藏>",
                FeedbackReport.Sanitize($"{scheme}://{user}@proxy.example:7897?mode=synthetic-query"));
    }

    [Fact]
    public void GitHubCredentialsAreRemovedEvenOutsideHeaderLines()
    {
        foreach (var prefix in new[] { "ghp_", "github_pat_", "gho_", "ghu_", "ghs_", "ghr_", "Bearer ", "Authorization: Bearer " })
        {
            var value = Guid.NewGuid().ToString("N") + "_test";
            var result = FeedbackReport.Sanitize($"更新失败 {prefix}{value}\n下一行");
            Assert.DoesNotContain(value, result);
            Assert.Contains("<已隐藏>", result);
            Assert.Contains("下一行", result);
        }
    }

    [Fact]
    public void ExportContainsOnlyReviewedTextAndAnExplicitlySelectedFrozenScreenshot()
    {
        var now = DateTimeOffset.Now;
        var frame = new byte[] { 1, 2, 3 };
        RecognitionDiagnostics.Record(now, "商店识别", frame, new { Name = "风絮", Region = new { X = .1, Y = .8 } });
        var report = FeedbackReport.Prepare();
        RecognitionDiagnostics.Record(now.AddMilliseconds(1), "商店识别", [4, 5], new { Name = "仇白" });
        report.Recognition!.Frame.Should().BeSameAs(frame);
        var path = Path.Combine(_directory, "report.zip");
        report.Export(path, "识别有误", "风絮未高亮", "打开商店", false);
        using (var zip = ZipFile.OpenRead(path))
        {
            zip.Entries.Select(x => x.FullName).Should().Equal("反馈说明.txt");
            using var reader = new StreamReader(zip.Entries[0].Open());
            reader.ReadToEnd().Should().Be(report.Preview("识别有误", "风絮未高亮", "打开商店"));
        }
        var withImage = Path.Combine(_directory, "with-image.zip");
        report.Export(withImage, "识别有误", "风絮未高亮", "打开商店", true);
        using var included = ZipFile.OpenRead(withImage);
        included.Entries.Should().HaveCount(2);
        using var image = included.GetEntry("识别画面.png")!.Open();
        using var bytes = new MemoryStream(); image.CopyTo(bytes);
        bytes.ToArray().Should().Equal(frame);
        Action overwrite = () => report.Export(path, "程序报错", "描述", "步骤", false);
        overwrite.Should().Throw<IOException>();
    }

    [Fact]
    public void TwoMegabyteLogPreviewIsBoundedAndZipKeepsTheFullSanitizedTail()
    {
        const int lineCount = 8192;
        const string fakeToken = "synthetic-feedback-value";
        var log = new StringBuilder(2 * 1024 * 1024);
        for (var line = 0; line < lineCount; line++)
            log.Append($"[INFO] sample-{line:0000}".PadRight(211, '.'))
                .Append($" api_key={fakeToken}".PadRight(44)).Append('\n');
        var path = AppLogger.LogFilePath!;
        File.WriteAllText(path, log.ToString());
        Assert.Equal(2 * 1024 * 1024, new FileInfo(path).Length);

        var report = FeedbackReport.Prepare();
        var summary = report.PreviewSummary("问题", "描述", "步骤");
        var summaryLog = summary.Split("近期日志：\n", StringSplitOptions.None)[1];
        var noticeEnd = summaryLog.IndexOf('\n');
        var tail = summaryLog[(noticeEnd + 1)..];
        Assert.Contains($"共 {lineCount} 行", summaryLog[..noticeEnd]);
        Assert.Contains("实际导出包含完整近期日志", summaryLog[..noticeEnd]);
        Assert.InRange(Encoding.UTF8.GetByteCount(tail), 1, 16 * 1024);
        Assert.InRange(tail.Split('\n').Length, 1, 120);
        Assert.EndsWith(report.Logs.TrimEnd('\n').Split('\n')[^1], tail);
        Assert.DoesNotContain("sample-0000", tail);
        Assert.DoesNotContain(fakeToken, summary);

        var zipPath = Path.Combine(_directory, "full-log.zip");
        report.Export(zipPath, "问题", "描述", "步骤", false);
        using var zip = ZipFile.OpenRead(zipPath);
        using var reader = new StreamReader(zip.GetEntry("反馈说明.txt")!.Open());
        var exported = reader.ReadToEnd();
        Assert.Equal(report.Preview("问题", "描述", "步骤"), exported);
        Assert.EndsWith(report.Logs, exported);
        Assert.Contains("sample-0000", exported);
        Assert.Contains("sample-8191", exported);
        Assert.DoesNotContain(fakeToken, exported);
    }

    [Fact]
    public void SummaryLimitsShortLinesAndKeepsUnicodeIntactInLongLines()
    {
        var shortLines = string.Join("\r\n", Enumerable.Range(1, 125).Select(i => $"row-{i:000}")) + "\r\n";
        var byLines = new FeedbackReport("版本", shortLines, null).PreviewSummary("问题", "", "");
        Assert.Contains("末尾 120 行", byLines);
        Assert.Contains("共 125 行", byLines);
        Assert.DoesNotContain("row-005", byLines);
        Assert.Contains("row-006", byLines);
        Assert.Contains("row-125", byLines);

        var longLine = string.Concat(Enumerable.Repeat("𠮷", 5000)) + " END";
        var byBytes = new FeedbackReport("版本", longLine, null).PreviewSummary("问题", "", "");
        var cut = byBytes[(byBytes.LastIndexOf('\n') + 1)..];
        Assert.Contains("末尾 1 行", byBytes);
        Assert.EndsWith(" END", cut);
        Assert.InRange(new UTF8Encoding(false, true).GetByteCount(cut), 16 * 1024 - 3, 16 * 1024);
        Assert.EndsWith(cut, longLine);
    }

    [Fact]
    public void BmpSnapshotExportsAsPngWithoutChangingPixels()
    {
        using var bitmap = new Bitmap(2, 2, PixelFormat.Format24bppRgb);
        bitmap.SetPixel(0, 0, Color.Red);
        bitmap.SetPixel(1, 0, Color.Lime);
        bitmap.SetPixel(0, 1, Color.Blue);
        bitmap.SetPixel(1, 1, Color.White);
        var frame = ImageBytes.Encode(bitmap);
        var report = new FeedbackReport("测试", "", new(DateTimeOffset.Now, "ADB 商店识别", frame, "{}"));
        var path = Path.Combine(_directory, "bmp-snapshot.zip");
        report.Export(path, "识别有误", "", "", true);
        using var zip = ZipFile.OpenRead(path);
        using var image = zip.GetEntry("识别画面.png")!.Open();
        using var bytes = new MemoryStream();
        image.CopyTo(bytes);
        bytes.Position = 0;
        using var png = new Bitmap(bytes);
        Assert.Equal(ImageFormat.Png.Guid, png.RawFormat.Guid);
        for (int y = 0; y < bitmap.Height; y++)
        for (int x = 0; x < bitmap.Width; x++)
            Assert.Equal(bitmap.GetPixel(x, y), png.GetPixel(x, y));
    }

    [Fact]
    public void BothFeedbackArchivesKeepTheConnectionCauseAfterLogTruncation()
    {
        var missing = Path.Combine(_directory, "missing-adb.exe");
        var error = Assert.Throws<IOException>(() => AdbGameScreens.Run(missing, ["devices"]));
        FeedbackReport.RecordConnectionFailure("查找屏幕失败", error.Message);
        File.ReadAllText(AppLogger.LogFilePath!).Should().Contain("Windows 错误 2").And.NotContain(missing);
        File.AppendAllText(AppLogger.LogFilePath!, new string('x', 3 * 1024 * 1024) + "\n");
        var history = new RecognitionSampleHistory();
        history.Begin("识别", 1);
        var report = FeedbackReport.Prepare();
        foreach (var sample in new RecognitionSample?[] { null, history.Freeze().Single() })
        {
            var path = Path.Combine(_directory, $"connection-{sample is null}.zip");
            (report with { Selected = sample }).Export(path, "程序报错", "", "", false);
            using var zip = ZipFile.OpenRead(path);
            using var reader = new StreamReader(zip.GetEntry("反馈说明.txt")!.Open());
            reader.ReadToEnd().Should().Contain("查找屏幕失败").And.Contain("Windows 错误 2").And.NotContain(missing);
        }
    }

    [Fact]
    public void GameMarksReopenTogetherWithTheOriginalFramesAndPlayerCorrection()
    {
        var game = Guid.NewGuid();
        var now = DateTimeOffset.Now;
        var unit = new LiveUnit(new(new(4,1),1,new(1,2),[],null),4,"烈夏",null,false,false);
        var copy = unit with { Id = 7, Mark = unit.Mark with { Slot = new(2,3) } };
        var before = new FieldObservation(game,new(now,"第三回合原图",[1]),"city",3,[unit],[]);
        var slot = new FieldSlot(4,0);
        var after = new FieldObservation(game,new(now.AddSeconds(1),"第四回合原图",[2]),"city",4,[unit,copy],["烈夏"])
        { Readings = new Dictionary<FieldSlot,SlotReading> { [slot] = new(new(20,30,40,50),"角标与已知棋盘外观均未匹配") } };
        var roster = new LiveRoster("city",4,[unit,copy]) { Observations = [before,after] };
        var sample = FieldFeedback.Mark(roster,slot,"战斗 · 候选：暴躁铁皮 · 替补：暴躁铁皮",null);
        FieldFeedback.Save(_directory,game,sample);
        FieldFeedback.Save(_directory,game,new(4,"干员复核 · C7","focus=B7",now.AddMinutes(1),
            [new(now,"点击前",[3]),new(now,"选中 B7",[4])]) { Actions = ["点击 (741,266) · 1280×720"] });
        FieldFeedback.Save(_directory,Guid.NewGuid(),sample with { Kind = "下一局" });
        var games = FieldFeedback.LoadGames(_directory);
        Assert.Equal(2,games.Length);
        var report = games.Single(s => s.Cases.Length == 2);
        report.Cases[0] = report.Cases[0] with { Expected = "A7 折桠" };
        var path = Path.Combine(_directory,"整局.zip");
        new FeedbackReport("测试","",null) { Selected = report }.Export(path,"识别有误","","",true);
        using var zip = ZipFile.OpenRead(path);
        using var text = new StreamReader(zip.GetEntry("反馈说明.txt")!.Open());
        text.ReadToEnd().Should().Contain("A7 折桠").And.Contain("新增 #7").And.Contain("替补：暴躁铁皮")
            .And.Contain("focus=B7").And.Contain("X=20").And.Contain("741,266");
        using var manifest = JsonDocument.Parse(zip.GetEntry("recognition.json")!.Open());
        int index = manifest.RootElement.GetProperty("cases")[0].GetProperty("InputFrame").GetInt32()-1;
        var file = manifest.RootElement.GetProperty("frames")[index].GetProperty("file").GetString()!;
        using var image = zip.GetEntry(file)!.Open();
        Assert.Equal(2,image.ReadByte());
    }

    [Fact]
    public void BatchExportKeepsFailedAndEditedRecordsPending()
    {
        var now = DateTimeOffset.Now;
        var sample = new RecognitionSample(6,"C5","待复核",now,[new(now,"棋盘",[1,2])]);
        FieldFeedback.Save(_directory,Guid.NewGuid(),sample);
        FieldFeedback.Save(_directory,Guid.NewGuid(),sample);
        var games = FieldFeedback.LoadGames(_directory);
        var records = games.SelectMany(g => g.GameRecords).ToArray();
        var feedback = new FeedbackReport("测试", $"[DeployOwnership] 对局 {games[0].Game:N} 卡达 0 → 1\n[DeployOwnership] 对局 {games[1].Game:N} 维伊 1 → 1", null);
        var path = Path.Combine(_directory,"两局.zip");
        File.WriteAllText(path,"已有文件");
        Assert.Throws<IOException>(() => feedback.Export(path,"识别有误","","",true,records));
        Assert.All(FieldFeedback.LoadGames(_directory).SelectMany(g => g.GameRecords),r => Assert.True(r.Pending));
        path = Path.Combine(_directory,"成功.zip");
        feedback.Export(path,"识别有误","","",true,records);
        using var archive = ZipFile.OpenRead(path);
        Assert.Equal(2,archive.Entries.Count(e => e.Name == "recognition.json"));
        Assert.Equal(2,archive.Entries.Count(e => e.Name == "01.png"));
        using var history = new StreamReader(archive.GetEntry($"对局-{games[0].Game:N}/持有记录.txt")!.Open());
        history.ReadToEnd().Should().Contain("卡达 0 → 1").And.NotContain("维伊");
        Assert.NotNull(archive.GetEntry($"对局-{games[1].Game:N}/持有记录.txt"));
        Assert.All(FieldFeedback.LoadGames(_directory).SelectMany(g => g.GameRecords),r => Assert.False(r.Pending));
        FieldFeedback.SetNote(games[0],0,"卡达");
        var edited = Assert.Single(FieldFeedback.LoadGames(_directory).SelectMany(g => g.GameRecords), r => r.Pending);
        Assert.Equal("卡达",edited.Note);
        var corrected = Path.Combine(_directory,"补充.zip");
        feedback.Export(corrected,"识别有误","","",false,[edited]);
        using var second = ZipFile.OpenRead(corrected);
        Assert.DoesNotContain(second.Entries,e => e.Name.EndsWith(".png"));
        using var json = JsonDocument.Parse(second.Entries.Single(e => e.Name == "recognition.json").Open());
        Assert.Equal("卡达",json.RootElement.GetProperty("expected").GetString());
    }

    [Fact]
    public void PreparationBoundsLargeLogsAndKeepsTheLatestFailure()
    {
        File.WriteAllText(AppLogger.LogFilePath!, new string('x', 3 * 1024 * 1024) + "\n[ERROR] latest failure\n");
        var report = FeedbackReport.Prepare();
        report.Logs.Should().Contain("仅包含末尾").And.Contain("latest failure");
        report.Logs.Length.Should().BeLessThan(2 * 1024 * 1024 + 100);
    }

    [Fact]
    public void MissingLogStillAllowsFeedbackWithoutExposingItsLocalPath()
    {
        File.Delete(AppLogger.LogFilePath!);
        var report = FeedbackReport.Prepare();
        report.Logs.Should().Contain("无法读取日志").And.NotContain(_directory);
        report.Export(Path.Combine(_directory, "without-log.zip"), "程序报错", "无法启动", "", false);
        File.Exists(Path.Combine(_directory, "without-log.zip")).Should().BeTrue();
    }

    [Fact]
    public void LateRecognitionCannotReplaceNewerFrameAndOversizeImagesAreNotRetained()
    {
        var now = DateTimeOffset.Now;
        RecognitionDiagnostics.Record(now, "new", [2], new { Status = "new" });
        RecognitionDiagnostics.Record(now.AddSeconds(-1), "late", [1], new { Status = "old" });
        RecognitionDiagnostics.Latest!.Source.Should().Be("new");
        RecognitionDiagnostics.Record(now.AddSeconds(1), "large", new byte[RecognitionDiagnostics.MaximumFrameBytes + 1], new { Status = "too large" });
        RecognitionDiagnostics.Latest!.Frame.Should().BeEmpty();
        RecognitionDiagnostics.Latest.Result.Should().Contain("too large");
    }

    [Fact]
    public async Task RecognitionSourcesOnlyLogChangesAcrossPacketsAndPeriodicFrames()
    {
        AppLogger.SetGamePresenceCheck(static () => true);
        using var bitmap = new Bitmap(960, 540);
        var image = ImageBytes.Encode(bitmap);
        var engine = new Mock<IOcrEngine>();
        engine.Setup(x => x.RecognizeRegionAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync([]);
        engine.Setup(x => x.RecognizeLineAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync([]);
        using var scanner = new OcrScannerService(() => image, new GarrisonOcrStrategy(), new ShopReader(engine.Object, []), engine.Object, new(), []);
        var snapshot = new PassiveMatchSnapshot
        {
            ViewOwnership = ViewOwnership.Own, MatchGeneration = 1, Mode = "标准模拟", Diy = [new(11, 1)],
            Round = FieldGroup<RoundState>.Complete(new(6, 3), 1),
            Economy = FieldGroup<EconomyState>.Complete(new(21, 1, 0, 5, [new(0, 2, 311, false)]), 1),
            Roster = new([], 1, DataFreshness.Complete), Preview = new(6, ["源石虫"]) { FromPreview = true }
        };
        string[] Sources() => File.ReadLines(AppLogger.LogFilePath!).Where(line => line.Contains("[RecognitionSource]")).ToArray();
        scanner.ApplyPassiveSnapshot(snapshot);
        var initial = Sources();
        Assert.Equal(5, initial.Length);
        Assert.Contains(initial, line => line.EndsWith("capability=shop from=None to=Passive trigger=EventWake reason=passive-ready"));
        for (int i = 0; i < 10; i++)
        {
            scanner.ApplyPassiveSnapshot(snapshot with { Events = i + 1, Economy = FieldGroup<EconomyState>.Complete(
                snapshot.Economy.Value! with { Money = (byte)(21 + i) }, i + 2) });
            await scanner.ScanAsync(periodic: true);
        }
        Assert.Equal(initial, Sources());
        var fallback = snapshot with { Diy = default, Roster = snapshot.Roster.Stale() };
        scanner.ApplyPassiveSnapshot(fallback);
        var changes = Sources().Skip(initial.Length).ToArray();
        Assert.Equal(3, changes.Length);
        Assert.Contains(changes, line => line.EndsWith("capability=shop from=Passive to=Visual trigger=Periodic reason=missing-diy"));
        Assert.Contains(changes, line => line.EndsWith("capability=board from=Hybrid to=Visual trigger=Periodic reason=roster-stale"));
        Assert.Contains(changes, line => line.EndsWith("capability=opening from=Passive to=Visual trigger=Periodic reason=opening-incomplete"));
        for (int i = 0; i < 10; i++)
        {
            scanner.ApplyPassiveSnapshot(fallback with { Events = i + 1 });
            await scanner.ScanAsync(periodic: true);
        }
        Assert.Equal(8, Sources().Length);
        scanner.ApplyPassiveSnapshot(null);
        Assert.Contains(Sources(), line => line.EndsWith("capability=economy from=Passive to=Visual trigger=Periodic reason=disconnected"));

        scanner.ApplyPassiveSnapshot(snapshot);
        using var spectating = new Bitmap(1280, 720);
        foreach (var (x, y) in new[] { (505, 616), (515, 616), (525, 616), (30, 150), (68, 150), (28, 179) })
            spectating.SetPixel(x, y, Color.White);
        image = ImageBytes.Encode(spectating);
        await scanner.ScanAsync(periodic: true);
        var veto = Sources();
        Assert.Contains(veto, line => line.EndsWith("capability=shop from=Passive to=Visual trigger=Periodic reason=spectating"));
        for (int i = 0; i < 10; i++)
        {
            scanner.ApplyPassiveSnapshot(snapshot with { Economy = FieldGroup<EconomyState>.Complete(
                snapshot.Economy.Value! with { Money = (byte)(30 + i) }, i + 2) });
            await scanner.ScanAsync(periodic: true);
        }
        Assert.Equal(veto, Sources());
        image = ImageBytes.Encode(bitmap);
        await scanner.ScanAsync(periodic: true);
        Assert.Contains(Sources().Skip(veto.Length), line => line.EndsWith("capability=shop from=Visual to=Passive trigger=EventWake reason=passive-ready"));
    }

    [Fact]
    public async Task ScannerPairsOneCapturedFrameWithResultsWithoutAdditionalCapturesOrOcr()
    {
        using var bitmap = new Bitmap(960, 540);
        using var image = new MemoryStream(); bitmap.Save(image, ImageFormat.Png);
        var frame = image.ToArray();
        var captures = 0;
        var engine = new Mock<IOcrEngine>();
        engine.Setup(x => x.RecognizeRegionAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(Array.Empty<OcrTextResult>());
        engine.Setup(x => x.RecognizeLineAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(Array.Empty<OcrTextResult>());
        using var scanner = new OcrScannerService(() => { captures++; return frame; }, new GarrisonOcrStrategy(),
            new ShopReader(engine.Object, []), engine.Object, new(), []);
        await scanner.ScanNowAsync();
        captures.Should().Be(1);
        RecognitionDiagnostics.Latest!.Frame.Should().BeSameAs(frame);
        RecognitionDiagnostics.Latest.Result.Should().Contain("未检测到展开的商店");
        var calls = engine.Invocations.Count;
        var report = FeedbackReport.Prepare();
        report.Export(Path.Combine(_directory, "scanner.zip"), "识别有误", "漏识别", "", true);
        captures.Should().Be(1);
        engine.Invocations.Count.Should().Be(calls, "preparation and export reuse the frame and never run OCR");
    }

    [Fact]
    public void FrozenEventExportsOrderedPreviewedFramesAndOmitsImagesWhenUnchecked()
    {
        var history = new RecognitionSampleHistory();
        var id = history.Begin("干员复核 · D8", 8);
        history.Step(id, "点击前", [0x89, 0x50, 1]);
        history.Step(id, "目标 D8 · 点击 900,390");
        history.Step(id, "选中 D9", [0x89, 0x50, 2]);
        var selected = Assert.Single(history.Freeze());
        history.Step(id, "后续扫描");
        var report = new FeedbackReport("本机版本", "[LiveField] selected=D9\n[Private] unrelated", null) { Selected = selected };
        var preview = report.Preview("识别有误","", "");
        Assert.Contains("目标 D8", preview);
        Assert.Equal(preview, report.PreviewSummary("识别有误", "", ""));
        Assert.Contains("选中 D9", preview);
        Assert.DoesNotContain("unrelated", preview);
        Assert.DoesNotContain("后续扫描", preview);
        foreach (var include in new[] { true, false })
        {
            var path = Path.Combine(_directory, $"event-{include}.zip");
            report.Export(path, "识别有误", "", "", include);
            using var zip = ZipFile.OpenRead(path);
            Assert.Equal(include ? 4 : 1, zip.Entries.Count);
            using var reader = new StreamReader(zip.GetEntry("反馈说明.txt")!.Open());
            Assert.Equal(preview, reader.ReadToEnd());
            for (int i = 0; include && i < selected.Frames.Length; i++)
            {
                using var manifest = JsonDocument.Parse(zip.GetEntry("recognition.json")!.Open());
                var pathInZip = manifest.RootElement.GetProperty("frames")[i].GetProperty("file").GetString()!;
                using var encoded = zip.GetEntry(pathInZip)!.Open();
                using var bytes = new MemoryStream();
                encoded.CopyTo(bytes);
                Assert.Equal(selected.Frames[i].Image, bytes.ToArray());
                Assert.EndsWith(selected.Frames[i].Extension, pathInZip);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SampleArchiveConvertsBmpAndKeepsPngAndJpegBytes(bool batch)
    {
        using var bitmap = new Bitmap(16, 10, PixelFormat.Format24bppRgb);
        bitmap.SetPixel(7, 3, Color.OrangeRed);
        var bmp = ImageBytes.Encode(bitmap);
        var png = ImageBytes.ToPng(bmp);
        using var jpeg = new MemoryStream();
        bitmap.Save(jpeg, ImageFormat.Jpeg);
        var jpg = jpeg.ToArray();
        var now = DateTimeOffset.Now;
        var sample = new RecognitionSample(4, "小怪名单", "完整", now,
            [new(now, "BMP", bmp), new(now, "PNG", png), new(now, "JPEG", jpg)]);
        var report = new FeedbackReport("本机版本", "", null) { Selected = sample };
        IReadOnlyList<RecognitionSample>? records = null;
        if (batch)
        {
            FieldFeedback.Save(_directory, Guid.NewGuid(), sample);
            records = Assert.Single(FieldFeedback.LoadGames(_directory)).GameRecords;
        }
        var path = Path.Combine(_directory, "sample-formats.zip");
        report.Export(path, "识别有误", "", "", true, records);

        using var zip = ZipFile.OpenRead(path);
        var entry = Assert.Single(zip.Entries, e => e.Name == "recognition.json");
        var folder = entry.FullName[..^entry.Name.Length];
        using var manifest = JsonDocument.Parse(entry.Open());
        var files = manifest.RootElement.GetProperty("frames").EnumerateArray()
            .Select(f => f.GetProperty("file").GetString()!).ToArray();
        Assert.EndsWith("01.png", files[0]);
        Assert.EndsWith("02.png", files[1]);
        Assert.EndsWith("03.jpg", files[2]);
        Assert.DoesNotContain(zip.Entries, e => e.Name.EndsWith(".bmp"));
        using var converted = Read(files[0]);
        using var image = new Bitmap(converted);
        Assert.Equal(ImageFormat.Png, image.RawFormat);
        Assert.Equal(bitmap.GetPixel(7, 3), image.GetPixel(7, 3));
        using var copyPng = Read(files[1]);
        using var copyJpg = Read(files[2]);
        Assert.Equal(png, copyPng.ToArray());
        Assert.Equal(jpg, copyJpg.ToArray());

        MemoryStream Read(string file)
        {
            using var source = zip.GetEntry(folder + file)!.Open();
            var bytes = new MemoryStream();
            source.CopyTo(bytes);
            bytes.Position = 0;
            return bytes;
        }
    }

    [Fact]
    public void SampleBuffersKeepRecentFramesAndEnforceTheirByteLimits()
    {
        var history = new RecognitionSampleHistory();
        var frame = new byte[12 * 1024 * 1024];
        for (int i = 0; i < 18; i++)
        {
            history.Observe(frame, 4, DateTimeOffset.Now);
            var id = history.Begin($"事件{i}", 4, true);
            history.Step(id, "核对", frame);
        }
        var groups = history.Freeze();
        Assert.Equal("事件17", groups[0].Kind);
        Assert.InRange(groups[..^1].Sum(s => s.Frames.Sum(f => f.Image.Length)), 1, RecognitionSampleHistory.EventBytes);
        Assert.InRange(groups[^1].Frames.Sum(f => f.Image.Length), 1, RecognitionSampleHistory.RecentBytes);
        history.ClearRecent();
        Assert.DoesNotContain(history.Freeze(), s => s.Kind == "最近游戏画面");
    }

    [Fact]
    public void MeasureSnapshotRetentionCost()
    {
        var frame = new byte[1024 * 1024];
        var result = new { Status = "完成", Items = new[] { new { Name = "风絮", X = .1, Y = .8, Width = .1, Height = .03 } }, RawText = new string('识', 500) };
        var now = DateTimeOffset.Now;
        RecognitionDiagnostics.Record(now, "benchmark", frame, result);
        const int count = 2000;
        var bytes = GC.GetAllocatedBytesForCurrentThread();
        var watch = Stopwatch.StartNew();
        for (var i = 1; i <= count; i++) RecognitionDiagnostics.Record(now.AddTicks(i), "benchmark", frame, result);
        watch.Stop();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
        RecognitionDiagnostics.Latest!.Frame.Should().BeSameAs(frame);
        var evidence = new { Iterations = count, AddedMillisecondsPerFrame = watch.Elapsed.TotalMilliseconds / count,
            AllocatedBytesPerFrame = allocated / count, RetainedFrameBytes = frame.Length, MaximumRetainedFrameBytes = RecognitionDiagnostics.MaximumFrameBytes,
            AdditionalCaptureCalls = 0, AdditionalOcrCalls = 0 };
        Directory.CreateDirectory(TestOutput.Directory);
        File.WriteAllText(Path.Combine(TestOutput.Directory, "feedback-performance.json"), JsonSerializer.Serialize(evidence));
    }

    public void Dispose()
    {
        _logPath.SetValue(null, _previousLog); _presence.SetValue(null, _previousPresence); _snapshot.SetValue(null, _previousSnapshot);
        Directory.Delete(_directory, true);
    }
}
