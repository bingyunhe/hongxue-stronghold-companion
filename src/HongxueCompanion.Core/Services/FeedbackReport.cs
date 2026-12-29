using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services.PassiveCapture;

namespace HongxueCompanion.Core.Services;

public sealed record OverlayWindowSnapshot(bool IsVisible, bool Topmost, double Left, double Top, double Width,
    double Height, double DpiScale, string Reason, int ShopMarkers, int Placements, int Routes);

public sealed record OverlaySnapshot(bool Board, bool Plan, bool Routes, bool HideWithAssistant, bool IsAdministrator,
    OverlayWindowSnapshot? Window, ShopMarkerMode Mode, ShopMarkerAnchor Anchor, int EnabledRules)
{
    internal string Format()
    {
        static string State(bool value) => value ? "开" : "关";
        static string YesNo(bool value) => value ? "是" : "否";
        var position = Anchor switch
        {
            ShopMarkerAnchor.NameTop => "名称上方",
            ShopMarkerAnchor.CardTopCenter => "顶部居中",
            ShopMarkerAnchor.CardTopLeft => "左上角",
            ShopMarkerAnchor.CardTopRight => "右上角",
            _ => Anchor.ToString()
        };
        var text = $"覆盖层状态：\n棋盘覆盖层（游戏内显示）：{State(Board)}，推荐站位：{State(Plan)}，" +
            $"敌人路线覆盖层：{State(Routes)}，隐藏助手时隐藏覆盖层：{State(HideWithAssistant)}\n" +
            $"商店追踪标记：{(Mode == ShopMarkerMode.Icon ? "图标" : "文字")}，锚点：{position}，启用自定义规则数：{EnabledRules}\n" +
            $"助手权限：{(IsAdministrator ? "管理员" : "普通权限")}\n";
        if (Window is not { } w) return text + "窗口：未创建";
        var bounds = double.IsFinite(w.Left) && double.IsFinite(w.Top)
            ? $"{w.Left:0.##}, {w.Top:0.##}, {w.Width:0.##}×{w.Height:0.##}" : "尚未定位";
        return text + $"窗口：已创建，IsVisible：{YesNo(w.IsVisible)}，Topmost：{YesNo(w.Topmost)}\n" +
            $"窗口矩形（DIP）：{bounds}，DPI 缩放：{w.DpiScale * 100:0.##}%\n显示状态或隐藏原因：{w.Reason}\n" +
            $"商店追踪标记数：{w.ShopMarkers}，棋盘站位标记数：{w.Placements}，敌人路线条数：{w.Routes}";
    }
}

public sealed record PassiveCaptureSnapshot(bool Enabled, PassiveStatus Status, bool HasLocalTimeline,
    bool HasLocalDraft, int PlannedRoundCount)
{
    internal string Format() =>
        $"旁路监听状态：{(Enabled ? "开" : "关")}（{Status.State}）\n摘要：{Status.Summary}\n" +
        $"事件数：{Status.Events}，回合：{Status.Round?.ToString() ?? "未知"}，阶段：{Status.Phase?.ToString() ?? "未知"}，" +
        $"视角：{Status.View}，本地复盘文件：{(HasLocalTimeline ? "有" : "无")}\n" +
        $"本地草稿文件：{(HasLocalDraft ? "有" : "无")}，整局波次计划：{(PlannedRoundCount > 0 ? $"有（{PlannedRoundCount} 回合）" : "无")}";
}

public sealed record FeedbackReport(string Environment, string Logs, RecognitionSnapshot? Recognition)
{
    public RecognitionSample[] Samples { get; init; } = [];
    public RecognitionSample? Selected { get; init; }
    public string? LocalChecks { get; init; }
    public CrashReport? Crash { get; init; }
    private string? ProfileDirectory { get; init; }
    public string Diagnostics => Crash == null ? Environment : $"{Environment}\n\n{Crash.Format()}";
    private static string? _latestConnectionFailure;
    private string? ConnectionFailure { get; init; }

    public static void RecordConnectionFailure(string operation, string reason)
    {
        var message = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} · {operation} · {Sanitize(reason)}";
        AppLogger.Warn("GameConnection", message);
        Volatile.Write(ref _latestConnectionFailure, message);
    }

    public static FeedbackReport Prepare(OverlaySnapshot? overlay = null, PassiveCaptureSnapshot? passive = null,
        DataAssetResolver? current = null, DataAssetResolver? pending = null, bool fellBack = false, string? profileDirectory = null)
    {
        RecognitionSample[] samples = [..FieldFeedback.LoadGames(), ..RecognitionDiagnostics.Samples.Freeze()];
        var snapshot = RecognitionDiagnostics.Latest;
        var version = Assembly.GetEntryAssembly()!.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        var details = $"程序版本：{version}\n系统：{RuntimeInformation.OSDescription}\n架构：{RuntimeInformation.ProcessArchitecture}\n运行时：{RuntimeInformation.FrameworkDescription}\n生成时间：{DateTimeOffset.Now:O}";
        if (current?.ActiveManifest is { } active)
        {
            var source = current.IsHotDataActive ? $"热更新，内置 {current.BuiltinVersion}" : fellBack ? "已回退内置" : "内置";
            details += $"\n游戏数据版本：{active.DataVersion}（{source}）";
            if (pending?.ActiveManifest is { } next) details += $"，待生效 {next.DataVersion}";
        }
        if (overlay is not null) details += "\n\n" + overlay.Format();
        if (passive is not null) details += "\n\n" + passive.Format();
        var checks = profileDirectory == null ? null : LocalEnvironmentCheck.Inspect(profileDirectory,
            AppContext.BaseDirectory, overlay?.IsAdministrator == true, passive);
        if (checks != null) details += "\n\n本机环境自检\n" + checks;
        var logs = "本次运行未找到可读取的日志。";
        var logPath = AppLogger.LogFilePath;
        if (logPath is not null)
        {
            try
            {
                using var input = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                const int limit = 2 * 1024 * 1024;
                var length = input.Length;
                var truncated = length > limit;
                if (truncated) input.Seek(length - limit, SeekOrigin.Begin);
                var bytes = new byte[(int)Math.Min(length, limit)];
                input.ReadExactly(bytes);
                logs = Encoding.UTF8.GetString(bytes);
                if (truncated) logs = "【日志较大，仅包含末尾约 2 MB】\n" + logs[(logs.IndexOf('\n') + 1)..];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logs = $"无法读取日志，仍可填写问题和导出已有识别记录。\n{ex.Message}";
            }
        }
        return new(Sanitize(details), Sanitize(logs), snapshot is null ? null : snapshot with { Result = Sanitize(snapshot.Result) })
        {
            Samples = samples, ConnectionFailure = Volatile.Read(ref _latestConnectionFailure),
            LocalChecks = checks, ProfileDirectory = profileDirectory,
            Crash = profileDirectory == null ? null : CrashReportStore.TryRead(profileDirectory)
        };
    }

    public string Preview(string category, string description, string steps) =>
        FormatPreview(category, description, steps, Selected is null ? Logs : string.Join("\n",
            Logs.Split('\n').Where(line => IsRecognitionLog(line)).TakeLast(120)));

    public string PreviewSummary(string category, string description, string steps) =>
        FormatPreview(category, description, steps, SummarizeLogs());

    private string FormatPreview(string category, string description, string steps, string logs) =>
        $"问题类型：{Sanitize(category)}\n问题描述：\n{Sanitize(description)}\n\n复现步骤：\n{Sanitize(steps)}\n\n{Diagnostics}" +
        (ConnectionFailure is null ? "" : $"\n\n本次运行最近一次模拟器连接失败：\n{ConnectionFailure}") + "\n\n识别记录：\n" +
        (Selected is { } sample ? $"{sample.Label}\n{Sanitize(sample.Result)}\n{Sanitize(string.Join("\n", sample.Actions))}\n" +
            string.Join("\n", sample.Frames.Select((f,i) => $"{i+1:00} · {f.Time:O} · {Sanitize(f.Step)}")) +
            string.Concat(sample.Cases.Where(c => c.Expected.Length > 0).Select(c => $"\n{c.Label} · 玩家说明：{Sanitize(c.Expected)}")) :
            Recognition is { } frame ? $"时间：{frame.CapturedAt:O}\n来源：{frame.Source}\n{frame.Result}" : "暂无识别记录。") +
        $"\n\n近期日志：\n{logs}";

    private string SummarizeLogs()
    {
        const int maxLines = 120;
        const int maxBytes = 16 * 1024;
        var lines = NewestLogLines(Logs);
        if (Selected is not null)
            lines = lines.Where(line => IsRecognitionLog(line.Span)).Take(maxLines);

        var tail = new List<ReadOnlyMemory<char>>(maxLines);
        int totalLines = 0, totalBytes = 0, shownBytes = 0;
        bool reachedByteLimit = false;
        foreach (var line in lines)
        {
            var bytes = Encoding.UTF8.GetByteCount(line.Span);
            totalBytes += bytes + (totalLines++ == 0 ? 0 : 1);
            if (totalLines > maxLines || reachedByteLimit) continue;

            var separator = tail.Count == 0 ? 0 : 1;
            var remaining = maxBytes - shownBytes - separator;
            if (bytes <= remaining)
            {
                tail.Add(line);
                shownBytes += bytes + separator;
                continue;
            }
            reachedByteLimit = true;
            var suffix = Utf8Tail(line, remaining);
            if (!suffix.IsEmpty) tail.Add(suffix);
        }
        if (Selected is null)
        {
            if (Logs.EndsWith('\n')) totalBytes++;
            if (totalLines <= maxLines && totalBytes <= maxBytes) return Logs;
        }

        var summary = new StringBuilder(shownBytes);
        if (totalLines > maxLines || totalBytes > maxBytes)
            summary.Append($"【预览仅显示末尾 {tail.Count} 行，实际导出包含完整近期日志（共 {totalLines} 行 / 约 {totalBytes / 1024d:0} KB）】\n");
        for (var index = tail.Count - 1; index >= 0; index--)
        {
            summary.Append(tail[index].Span);
            if (index > 0) summary.Append('\n');
        }
        return summary.ToString();
    }

    private static bool IsRecognitionLog(ReadOnlySpan<char> line) =>
        IsSharedLog(line) || line.Contains("[DeployOwnership]", StringComparison.Ordinal);

    // Batch exports keep ownership history in each selected game's own ledger.
    private static bool IsSharedLog(ReadOnlySpan<char> line) =>
        line.Contains("[LiveField]", StringComparison.Ordinal) || line.Contains("[RoundEnemy]", StringComparison.Ordinal) ||
        line.Contains("[ShopPurchase]", StringComparison.Ordinal) || line.Contains("[PassiveCapture]", StringComparison.Ordinal) ||
        line.Contains("[Timeline]", StringComparison.Ordinal) || line.Contains("[ShopLayout]", StringComparison.Ordinal) ||
        line.Contains("[RecognitionSource]", StringComparison.Ordinal);

    private static IEnumerable<ReadOnlyMemory<char>> NewestLogLines(string logs)
    {
        if (logs.Length == 0) yield break;
        var end = logs.EndsWith('\n') ? logs.Length - 1 : logs.Length;
        while (end >= 0)
        {
            var start = end == 0 ? 0 : logs.LastIndexOf('\n', end - 1) + 1;
            yield return logs.AsMemory(start, end - start);
            end = start - 1;
        }
    }

    private static ReadOnlyMemory<char> Utf8Tail(ReadOnlyMemory<char> line, int bytes)
    {
        var start = line.Length;
        while (start > 0 && bytes > 0)
        {
            Rune.DecodeLastFromUtf16(line.Span[..start], out var rune, out var consumed);
            if (rune.Utf8SequenceLength > bytes) break;
            bytes -= rune.Utf8SequenceLength;
            start -= consumed;
        }
        return line[start..];
    }

    public void Export(string path, string category, string description, string steps, bool includeScreenshot, IReadOnlyList<RecognitionSample>? records = null)
    {
        string pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write))
                if (records == null) WriteArchive(output, category, description, steps, includeScreenshot);
                else
                {
                    using var zip = new ZipArchive(output, ZipArchiveMode.Create);
                    using (var writer = new StreamWriter(zip.CreateEntry("反馈说明.txt").Open(), Encoding.UTF8))
                        writer.Write($"{Sanitize(category)}\n{Sanitize(description)}\n{Sanitize(steps)}\n{Diagnostics}\n{ConnectionFailure}\n" +
                                     string.Join("\n", Logs.Split('\n').Where(line => IsSharedLog(line)).TakeLast(120)));
                    foreach (var game in records.Select(r => r.Game).OfType<Guid>().Distinct())
                    {
                        var history = Logs.Split('\n').Where(line => line.Contains("[DeployOwnership]") && line.Contains(game.ToString("N"))).ToArray();
                        if (history.Length == 0) continue;
                        using var ledger = new StreamWriter(zip.CreateEntry($"对局-{game:N}/持有记录.txt").Open(), Encoding.UTF8);
                        ledger.Write(string.Join("\n", history));
                    }
                    foreach (var record in records)
                    {
                        var folder = $"对局-{record.Game:N}/{Path.GetFileNameWithoutExtension(record.StoragePath)}/";
                        var frames = new List<object>();
                        if (includeScreenshot)
                            foreach (var frame in record.Frames)
                            {
                                string file = $"{frames.Count + 1:00}.{ExportedFrameExtension(frame)}";
                                using var stream = zip.CreateEntry(folder + file, CompressionLevel.NoCompression).Open();
                                stream.Write(ImageBytes.ToPng(frame.Image));
                                frames.Add(new { file, step = Sanitize(frame.Step), frame.Time });
                            }
                        using var manifest = zip.CreateEntry(folder + "recognition.json").Open();
                        System.Text.Json.JsonSerializer.Serialize(manifest, new { record.Round, record.Started, kind = Sanitize(record.Kind),
                            result = Sanitize(record.Result), expected = Sanitize(record.Note), actions = record.Actions.Select(Sanitize), record.Correction, record.InputFrame, frames });
                    }
                }
            File.Move(pending, path);
            if (records is { Count: > 0 }) FieldFeedback.SaveStates(records,true);
            if (Crash != null && ProfileDirectory != null && !CrashReportStore.TryClear(ProfileDirectory, Crash))
                AppLogger.Warn("Feedback", "崩溃摘要已变化或无法清除。");
        }
        finally { File.Delete(pending); }
    }

    private void WriteArchive(Stream output, string category, string description, string steps, bool includeScreenshot)
    {
        using var zip = new ZipArchive(output, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(zip.CreateEntry("反馈说明.txt").Open(), Encoding.UTF8))
            writer.Write(Preview(category, description, steps));
        if (!includeScreenshot) return;
        if (Selected is { } sample)
        {
            var frames = sample.Frames.Select((frame, i) => new
            {
                file = $"frames/{i + 1:00}.{ExportedFrameExtension(frame)}", time = frame.Time, step = Sanitize(frame.Step)
            }).ToArray();
            using (var manifest = zip.CreateEntry("recognition.json").Open())
                System.Text.Json.JsonSerializer.Serialize(manifest, new { version = 1, round = sample.Round,
                    kind = Sanitize(sample.Kind), started = sample.Started, result = Sanitize(sample.Result),
                    actions = sample.Actions.Select(Sanitize), cases = sample.Cases.Select(c => c with { Expected = Sanitize(c.Expected) }), frames });
            for (int i = 0; i < sample.Frames.Length; i++)
            {
                var frame = sample.Frames[i];
                using var image = zip.CreateEntry(frames[i].file, CompressionLevel.NoCompression).Open();
                image.Write(ImageBytes.ToPng(frame.Image));
            }
            return;
        }
        if (Recognition is { Frame.Length: > 0 } snapshot)
        {
            using var image = zip.CreateEntry("识别画面.png", CompressionLevel.NoCompression).Open();
            image.Write(ImageBytes.ToPng(snapshot.Frame));
        }
    }

    private static string ExportedFrameExtension(SampleFrame frame) => frame.Extension == "jpg" ? "jpg" : "png";

    public static string Sanitize(string text)
    {
        const string scheme = @"(?i)((?:https?|socks4a?|socks5)://)";
        text = Regex.Replace(text, scheme + @"([^\s?""<>]+)\?[^\s""<>]*", "$1$2?<参数已隐藏>");
        text = Regex.Replace(text, scheme + @"[^\s/@?#""<>]+@", "$1<已隐藏>@");
        text = Regex.Replace(text, @"(?im)^.*?\b(?:cred|token|scanCode|scanId|uid)\b[""']?\s*[:=].*$", "<已隐藏>");
        text = Regex.Replace(text, @"(?i)((?<![a-z0-9])(?:authorization|cookie|set-cookie|password|passwd|secret|cdk|api[_-]?key|access[_-]?token|refresh[_-]?token|token|username|用户名)[""']?\s*[:=：])[^\r\n]*", "$1 <已隐藏>");
        text = Regex.Replace(text, @"(?i)(?:github_pat_|gh[pousr]_)[a-z0-9_-]+|\bBearer[ \t]+[a-z0-9._~+/-]+=*", "<已隐藏>");
        text = Regex.Replace(text, @"(?i)(?<![a-z0-9])(?:[a-z]:[\\/]|\\\\)[^\r\n""<>|]*", "<本地路径>");
        text = Regex.Replace(text, @"(?i)(?<![\w:/])/(?:users|home|mnt|opt|var|tmp|usr|private)/[^\r\n""<>|]*", "<本地路径>");
        var user = System.Environment.UserName;
        return user.Length == 0 ? text : text.Replace(user, "<本机用户>", StringComparison.OrdinalIgnoreCase);
    }
}
