using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
using System.Text.Json.Serialization;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.GameModes.GarrisonProtocol;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Tests.Services;

[Collection("Native OCR")]
public sealed class RecognitionBenchTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    [Fact, Trait("Category", "RecognitionBench"), Trait("Category", "LocalScreenshot")]
    public async Task RunOfflineRecognitionBenchmark()
    {
        var manifestPath = Environment.GetEnvironmentVariable("ASPASSISTANT_BENCH_MANIFEST");
        if (string.IsNullOrWhiteSpace(manifestPath) || !File.Exists(manifestPath))
            return;

        var repoRoot = Environment.GetEnvironmentVariable("ASPASSISTANT_BENCH_ROOT")
            ?? Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(manifestPath))!, "..", ".."));
        var outputPath = Environment.GetEnvironmentVariable("ASPASSISTANT_BENCH_OUTPUT")
            ?? Path.Combine(TestOutput.Directory, "bench-raw.json");

        var manifest = JsonSerializer.Deserialize<BenchManifest>(
            await File.ReadAllTextAsync(manifestPath), JsonOptions)
            ?? throw new InvalidOperationException($"Invalid manifest: {manifestPath}");

        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = (await GarrisonBoardStore.LoadAsync(data))!;
        var boardRecognizer = new BoardRecognizer(maps);
        var fieldReader = new LiveFieldReader(data, maps);

        var boardResults = new List<BoardBenchOutput>();
        bool warmedBoard = false;

        foreach (var sample in manifest.BoardSamples)
        {
            var fullPath = ResolveSamplePath(repoRoot, sample.Path);
            var bytes = await File.ReadAllBytesAsync(fullPath);
            var pixels = BmpPixels.TryRead(ImageBytes.ToBmp(bytes))
                ?? throw new InvalidOperationException($"Failed to decode board image: {fullPath}");

            if (!warmedBoard)
            {
                var warmMatch = boardRecognizer.Recognize(pixels);
                if (warmMatch != null)
                    _ = fieldReader.Read(pixels, warmMatch, identify: true, force: true);
                warmedBoard = true;
            }

            var sw = Stopwatch.StartNew();
            var match = boardRecognizer.Recognize(pixels);
            var marks = match != null
                ? fieldReader.Read(pixels, match, identify: true, force: true)
                : [];
            sw.Stop();

            boardResults.Add(new BoardBenchOutput
            {
                Id = sample.Id,
                RecognizedMap = match?.Map.Id,
                ElapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 3),
                Marks = marks.Select(m => new MarkOutput
                {
                    Slot = m.Slot.ToString(),
                    IsBench = m.Slot.Bench,
                    Tier = m.Tier,
                    StandaloneName = m.StandaloneName,
                    SpriteName = m.SpriteName,
                    TopCandidate = m.ShapeCandidates.Length > 0 ? m.ShapeCandidates[0].Name : null,
                    Top1Score = m.ShapeCandidates.Length > 0 ? Math.Round(m.ShapeCandidates[0].Score, 4) : null,
                    Top2Candidate = m.ShapeCandidates.Length > 1 ? m.ShapeCandidates[1].Name : null,
                    Top2Score = m.ShapeCandidates.Length > 1 ? Math.Round(m.ShapeCandidates[1].Score, 4) : null,
                    Margin = m.ShapeCandidates.Length > 1 ? Math.Round(m.ShapeCandidates[0].Score - m.ShapeCandidates[1].Score, 4) : null,
                    Candidates = m.ShapeCandidates.Take(5)
                        .Select(c => new CandidateOutput(c.Name, c.Tier, Math.Round(c.Score, 4)))
                        .ToList()
                }).ToList()
            });
        }

        var enemyResults = new List<EnemyBenchOutput>();
        if (manifest.EnemySamples.Count > 0)
        {
            using var ocr = new MaaOcrEngine(data);
            var routes = await GarrisonRoundRouteStore.LoadAsync(data);
            var bounties = HongxueCompanion.App.Views.CodexBounty.Load()
                .Select(b => b.Title)
                .ToHashSet(StringComparer.Ordinal);
            var enemyReader = new RoundEnemyReader(ocr, routes, bounties);

            foreach (var sample in manifest.EnemySamples)
            {
                var sw = Stopwatch.StartNew();
                var state = new RoundEnemyState();
                state.Observe(sample.Round);
                int pagesRead = 0;
                int scrolls = 0;
                bool? startsAtTop = null;
                bool? endsAtBottom = null;

                foreach (var relPage in sample.Pages)
                {
                    var fullPath = ResolveSamplePath(repoRoot, relPage);
                    var bytes = await File.ReadAllBytesAsync(fullPath);
                    using var stream = new MemoryStream(bytes);
                    using var frame = new Bitmap(stream);
                    var layout = RoundEnemyReader.Inspect(frame, true);
                    var read = await enemyReader.ReadAsync(
                        bytes, frame, layout, state.CoveredPage, sample.Mode, sample.Round);
                    if (read == null)
                        continue;

                    if (pagesRead > 0)
                        scrolls++;
                    pagesRead++;
                    startsAtTop ??= read.StartsAtTop;
                    endsAtBottom = read.EndsAtBottom;
                    state.ApplyRead(read);
                    if (state.Info?.HasCompleteList == true)
                        break;
                }
                sw.Stop();

                var info = state.Info;
                enemyResults.Add(new EnemyBenchOutput
                {
                    Id = sample.Id,
                    ElapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 3),
                    PagesRead = pagesRead,
                    Scrolls = scrolls,
                    HasCompleteList = info?.HasCompleteList ?? false,
                    IsPartial = info?.IsPartial ?? true,
                    Names = info?.Names?.ToList() ?? [],
                    Bounties = info?.Bounties?.ToList() ?? [],
                    Leaders = info?.Leaders?.ToList() ?? [],
                    Hint = info?.Hint
                });
            }
        }

        var payload = new BenchRawOutput
        {
            Version = manifest.Version,
            BaselineCommit = manifest.BaselineCommit,
            BoardResults = boardResults,
            EnemyResults = enemyResults
        };

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        await File.WriteAllTextAsync(outputPath, JsonSerializer.Serialize(payload, JsonOptions));
    }

    private static string ResolveSamplePath(string repoRoot, string path)
        => Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(repoRoot, path));

    private sealed class BenchManifest
    {
        public int Version { get; set; }
        public string? BaselineCommit { get; set; }
        public List<BoardSampleEntry> BoardSamples { get; set; } = [];
        public List<EnemySampleEntry> EnemySamples { get; set; } = [];
    }

    private sealed class BoardSampleEntry
    {
        public string Id { get; set; } = "";
        public string Path { get; set; } = "";
    }

    private sealed class EnemySampleEntry
    {
        public string Id { get; set; } = "";
        public List<string> Pages { get; set; } = [];
        public string Mode { get; set; } = "规程等级13";
        public int Round { get; set; }
    }

    private sealed class BenchRawOutput
    {
        public int Version { get; set; }
        public string? BaselineCommit { get; set; }
        public List<BoardBenchOutput> BoardResults { get; set; } = [];
        public List<EnemyBenchOutput> EnemyResults { get; set; } = [];
    }

    private sealed class BoardBenchOutput
    {
        public string Id { get; set; } = "";
        public string? RecognizedMap { get; set; }
        public double ElapsedMs { get; set; }
        public List<MarkOutput> Marks { get; set; } = [];
    }

    private sealed class MarkOutput
    {
        public string Slot { get; set; } = "";
        public bool IsBench { get; set; }
        public int Tier { get; set; }
        public string? StandaloneName { get; set; }
        public string? SpriteName { get; set; }
        public string? TopCandidate { get; set; }
        public double? Top1Score { get; set; }
        public string? Top2Candidate { get; set; }
        public double? Top2Score { get; set; }
        public double? Margin { get; set; }
        public List<CandidateOutput> Candidates { get; set; } = [];
    }

    private sealed record CandidateOutput(string Name, int Tier, double Score);

    private sealed class EnemyBenchOutput
    {
        public string Id { get; set; } = "";
        public double ElapsedMs { get; set; }
        public int PagesRead { get; set; }
        public int Scrolls { get; set; }
        public bool HasCompleteList { get; set; }
        public bool IsPartial { get; set; }
        public List<string> Names { get; set; } = [];
        public List<string> Bounties { get; set; } = [];
        public List<string> Leaders { get; set; } = [];
        public string? Hint { get; set; }
    }
}
