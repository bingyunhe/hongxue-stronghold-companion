using System.Reflection;
using System.Text.Json;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Core.Data;

public sealed record CrashReport(string Version, DateTimeOffset OccurredAt, string Source, string Stage,
    string ExceptionType, string Message, string StackTrace)
{
    public string Summary => $"上次运行异常退出（{OccurredAt.LocalDateTime:yyyy-MM-dd HH:mm} · {ExceptionType}）";
    internal string Format() => $"崩溃摘要（已脱敏）\n版本：{Version} · {OccurredAt:O} · {Source} / {Stage}\n{ExceptionType}：{Message}\n{StackTrace}";
}

public static class CrashReportStore
{
    internal const string FileName = "last-crash.json";
    private const int Limit = 16 * 1024;
    private static readonly object Gate = new();

    private static string Location(string? directory)
    {
        directory ??= Environment.GetEnvironmentVariable("ASPASSISTANT_SETTINGS_DIR")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), UserSettingsDirectory.FolderName);
        var root = Path.GetFullPath(directory);
        var data = Path.Combine(root, "data");
        var path = Path.Combine(data, FileName);
        ProfileLayout.RejectLink(root);
        ProfileLayout.RejectLink(data);
        ProfileLayout.RejectLink(path);
        return path;
    }

    // Bound input before running regexes in the fatal exception handler, then budget for JSON escaping.
    private static string Clean(string value, int length)
    {
        var text = FeedbackReport.Sanitize(value[..Math.Min(value.Length, Limit)]);
        return text.Length <= length ? text : text[..(length - 1)] + "…";
    }

    public static CrashReport? TrySave(string? directory, Exception error, string source, bool runtime)
    {
        try
        {
            var report = new CrashReport(Assembly.GetEntryAssembly()!.GetName().Version!.ToString(3),
                DateTimeOffset.Now, source, runtime ? "Runtime" : "Startup", Clean(error.GetType().Name, 120),
                Clean(error.Message, 512), Clean(error.StackTrace ?? "", 1900));
            var bytes = JsonSerializer.SerializeToUtf8Bytes(report);
            if (bytes.Length > Limit) return null;
            lock (Gate)
            {
                var path = Location(directory);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        output.Write(bytes);
                        output.Flush(true);
                    }
                    File.Move(temp, path, overwrite: true);
                }
                finally { File.Delete(temp); }
            }
            return report;
        }
        catch (Exception) { return null; } // Last chance handler must never throw.
    }

    public static CrashReport? TryRead(string directory)
    {
        try
        {
            using var file = new FileStream(Location(directory), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (file.Length is 0 or > Limit) return null;
            var report = JsonSerializer.Deserialize<CrashReport>(file);
            if (report == null || report.Source is not ("Dispatcher" or "AppDomain")
                || report.Stage is not ("Startup" or "Runtime") || report.OccurredAt == default
                || !Version.TryParse(report.Version, out _) || string.IsNullOrWhiteSpace(report.ExceptionType)
                || report.Message == null || report.StackTrace == null) return null;
            return report with
            {
                ExceptionType = Clean(report.ExceptionType, 120),
                Message = Clean(report.Message, 512),
                StackTrace = Clean(report.StackTrace, 1900)
            };
        }
        catch (Exception) { return null; }
    }

    public static bool TryClear(string directory, CrashReport expected)
    {
        try
        {
            lock (Gate)
            {
                if (TryRead(directory) != expected) return false;
                File.Delete(Location(directory));
                return true;
            }
        }
        catch (Exception) { return false; }
    }
}
