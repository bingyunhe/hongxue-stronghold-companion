using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;

namespace HongxueCompanion.Core.Data;

public sealed record DataAsset(string Path, [property: JsonRequired] long Size, string Sha256);

public sealed record DataManifest(int SchemaVersion, string DataVersion, string MinAppVersion,
    ImmutableArray<DataAsset> Files, ImmutableArray<string> Deleted, string? MaxAppVersion = null)
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal const string Filename = "data-manifest.json";

    public static DataManifest Read(string directory)
    {
        RejectLinkedRoot(directory);
        using var file = File.OpenRead(SafePath(directory, Filename));
        return Read(file);
    }

    internal static DataManifest Read(Stream file) =>
        JsonSerializer.Deserialize<DataManifest>(file, Json) ?? throw new InvalidDataException("数据清单为空");

    // Normalize omitted build/revision numbers, e.g. assembly 1.13.3.0 == manifest 1.13.3.
    internal static Version ParseVersion(string version)
    {
        if (version is null || !Regex.IsMatch(version, @"\A[0-9]+(\.[0-9]+){1,3}\z")
            || !Version.TryParse(version, out var value))
            throw new InvalidDataException("数据清单版本号无效");
        return new(value.Major, value.Minor, Math.Max(0, value.Build), Math.Max(0, value.Revision));
    }

    internal bool Supports(string appVersion)
    {
        var app = ParseVersion(appVersion);
        return SchemaVersion == 1 && app >= ParseVersion(MinAppVersion)
            && (MaxAppVersion == null || app <= ParseVersion(MaxAppVersion));
    }

    public void Validate(string appVersion)
    {
        _ = ParseVersion(DataVersion);
        if (!Supports(appVersion))
            throw new InvalidDataException("数据包与客户端版本不兼容");
        if (Files.IsDefault || Deleted.IsDefault)
            throw new InvalidDataException("清单缺少 files 或 deleted");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Check(string path)
        {
            CheckPath(path);
            if (path.Equals("covenants.user.json", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("不能覆盖本地盟约配置");
            if (!seen.Add(path)) throw new InvalidDataException($"重复的数据路径：{path}");
        }
        foreach (var entry in Files)
        {
            if (entry is null || entry.Size < 0 || entry.Sha256 is null
                || !Regex.IsMatch(entry.Sha256, @"\A[0-9a-f]{64}\z"))
                throw new InvalidDataException("清单文件信息无效");
            Check(entry.Path);
        }
        foreach (var path in Deleted) Check(path);
    }

    internal static void CheckPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\\') || Path.IsPathRooted(path)
            || path.Split('/').Any(part => part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ')
                || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || Regex.IsMatch(part, @"^(con|prn|aux|nul|com[1-9¹²³]|lpt[1-9¹²³]) *(\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            || Path.GetExtension(path).ToLowerInvariant() is not (".json" or ".png" or ".jpg" or ".bin")
            || Regex.IsMatch(path, @"^(update-history\.json$|data-manifest\.json$|maa_resource/|model/|tests/|icons/skin_avatars/)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            throw new InvalidDataException($"非法数据路径：{path}");
    }

    internal static void RejectLinkedRoot(string root)
    {
        for (var directory = new DirectoryInfo(root); directory != null; directory = directory.Parent)
            ProfileLayout.RejectLink(directory.FullName);
    }

    // Only validated relative paths or private, fixed metadata names reach here.
    internal static string SafePath(string root, string relative)
    {
        var path = Path.GetFullPath(root);
        ProfileLayout.RejectLink(path);
        foreach (var part in relative.Split('/'))
        {
            path = Path.Combine(path, part);
            ProfileLayout.RejectLink(path);
        }
        return path;
    }

    public void VerifyFiles(string directory, string appVersion)
    {
        Validate(appVersion);
        RejectLinkedRoot(directory);
        foreach (var entry in Files)
        {
            using var file = File.OpenRead(SafePath(directory, entry.Path));
            if (file.Length != entry.Size ||
                !Convert.ToHexString(SHA256.HashData(file)).Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"数据文件大小或 SHA-256 不符：{entry.Path}");
        }
    }
}
