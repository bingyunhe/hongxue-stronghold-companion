using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Services;
using Xunit.Abstractions;

namespace HongxueCompanion.Tests.Services;

internal sealed class FieldRulesData : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    private readonly DirectoryInfo _template;
    internal string DirectoryPath => _root.FullName;

    public FieldRulesData()
    {
        _template = _root.CreateSubdirectory("template");
        string source = Path.Combine(AppContext.BaseDirectory, "data", "template");
        foreach (var file in Directory.EnumerateFiles(source, "field-*").Append(Path.Combine(source, "city-expanded-field.json")))
            File.Copy(file, Path.Combine(_template.FullName, Path.GetFileName(file)));
    }

    public void Dispose()
    {
        foreach (var file in _template.EnumerateFiles()) file.Delete();
        _template.Delete();
        _root.Delete();
    }
}

public class FieldEmbeddingFallbackTests(ITestOutputHelper output)
{
    private static readonly string Data = Path.Combine(AppContext.BaseDirectory, "data");
    private static readonly string Model = Path.Combine(Data, "model", "field");

    private sealed class LocalReplayFactAttribute : FactAttribute
    {
        public LocalReplayFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("ASPASSISTANT_FIELD_REPLAY_MANIFEST") == null)
                Skip = "Requires locally reviewed frames and mvp-v4 reference scores.";
        }
    }

    [Fact]
    public void MissingDirectoryLeavesRulesIntactAndCancellationPropagates()
    {
        using var model = new FieldEmbeddingFallback(Path.Combine(Model, "absent"));
        using var bitmap = new Bitmap(96, 96);
        var frame = BmpPixels.TryRead(ImageBytes.Encode(bitmap))!;
        FieldEmbeddingFallback.Sample[] samples = [new(48, 77, 1, 0)];
        Assert.Empty(model.Predict(frame, samples, null, default));
        Assert.Empty(model.Predict(frame, samples, null, default));
        Assert.Throws<OperationCanceledException>(() => model.Predict(frame, samples, null, new(true)));
    }

    [Fact]
    public void ExcludingTheWinningOperatorRemovesAllOfItsPrototypes()
    {
        using var model = new FieldEmbeddingFallback(Model);
        using var bitmap = new Bitmap(96, 96);
        var frame = BmpPixels.TryRead(ImageBytes.Encode(bitmap))!;
        FieldEmbeddingFallback.Sample[] samples = [new(48, 77, 1, 0)];
        var prediction = Assert.Single(model.Predict(frame, samples, null, default));
        Assert.Equal(("截云", "承曦格雷伊", false, true), (prediction.First, prediction.Second, prediction.Accepted, prediction.Tta));
        Assert.Equal(0.2419150173664093, prediction.Cosine, 6);
        Assert.Equal(0.03492778539657593, prediction.Gap, 6);
        var first = prediction.First!;
        var other = Assert.Single(model.Predict(frame, samples, new HashSet<string> { first }, default));
        Assert.NotNull(other.First);
        Assert.DoesNotContain(first, new[] { other.First, other.Second });
    }

    [Theory]
    [InlineData("chibi_embed.onnx")]
    [InlineData("prototypes.bin")]
    [InlineData("prototypes_meta.json")]
    [InlineData("blind_thresholds.json")]
    public void CorruptArtifactDisablesOnlyTheFallback(string file)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            foreach (var source in Directory.EnumerateFiles(Model))
            {
                string target = Path.Combine(folder.FullName, Path.GetFileName(source));
                if (Path.GetFileName(source) == file) File.WriteAllBytes(target, [0]);
                else File.Copy(source, target);
            }
            using var bitmap = new Bitmap(96, 96);
            var frame = BmpPixels.TryRead(ImageBytes.Encode(bitmap))!;
            using var model = new FieldEmbeddingFallback(folder.FullName);
            FieldEmbeddingFallback.Sample[] samples = [new(48, 77, 1, 0)];
            Assert.Empty(model.Predict(frame, samples, null, default));
            // Restoring the file cannot re-arm a failed session in this reader.
            File.Copy(Path.Combine(Model, file), Path.Combine(folder.FullName, file), true);
            Assert.Empty(model.Predict(frame, samples, null, default));
        }
        finally
        {
            foreach (var entry in folder.EnumerateFiles()) entry.Delete();
            folder.Delete();
        }
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task FullyRecognizedBoardSkipsTemplateLibrariesAndOnlyPatrolReusesIdentities()
    {
        var maps = (await GarrisonBoardStore.LoadAsync(Data))!;
        using var reader = new LiveFieldReader(Data, maps);
        var image = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "Board", "palace-field-r3.png"));
        var frame = BmpPixels.TryRead(ImageBytes.ToBmp(image))!;
        var board = new BoardRecognizer(maps).Recognize(frame)!;
        var trace = new Dictionary<FieldSlot, SlotReading>();
        var first = reader.ReadWithTrace(frame, board, true, true, default, trace);
        Assert.Equal(5, first.Count);
        Assert.All(first, mark => Assert.StartsWith("mvp-v4 主识别", trace[mark.Slot].Decision));
        var original = first.Single(m => m.Slot.ToString() == "B5");
        var patrol = reader.Read(frame, board, true).Single(m => m.Slot == original.Slot);
        Assert.Same(original.Portrait, patrol.Portrait);
        var manual = reader.Read(frame, board, true, force: true).Single(m => m.Slot == original.Slot);
        Assert.NotSame(patrol.Portrait, manual.Portrait);
        Assert.Equal("灰喉", manual.StandaloneName);
        foreach (var field in new[] { "_sprites", "_shapes" })
        {
            var library = typeof(LiveFieldReader).GetField(field,
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(reader)!;
            Assert.False((bool)library.GetType().GetProperty(nameof(Lazy<object>.IsValueCreated))!.GetValue(library)!);
        }
    }

    [LocalReplayFact, Trait("Category", "LocalScreenshot")]
    public async Task FrozenReplayMatchesPythonAndMeasuresBoardBatches()
    {
        // Each manifest entry extends an ab_report row with the original frame path,
        // normal/wide EXTENT rectangles in local frame coordinates, pixel hashes and camera flag.
        var rows = JsonSerializer.Deserialize<JsonElement[]>(File.ReadAllBytes(
            Environment.GetEnvironmentVariable("ASPASSISTANT_FIELD_REPLAY_MANIFEST")!))!;
        Assert.Equal(35, rows.Length);
        var maps = (await GarrisonBoardStore.LoadAsync(Data))!;
        var recognizer = new BoardRecognizer(maps);
        using var reader = new LiveFieldReader(Data, maps);
        int standalone = 0, combined = 0, dev = 0, current = 0, count = 0, wrong = 0;
        double maxCosine = 0, maxGap = 0;
        (BmpPixels Frame, BoardMatch Board, bool Android, FieldEmbeddingFallback.Sample[] Batch)? busy = null;
        foreach (var group in rows.GroupBy(r => r.GetProperty("frame").GetString()!))
        {
            var frame = BmpPixels.TryRead(ImageBytes.ToBmp(File.ReadAllBytes(group.Key)))!;
            var records = group.ToArray();
            var samples = records.Select(r => new FieldEmbeddingFallback.Sample(
                r.GetProperty("normal").Deserialize<FieldEmbeddingFallback.Extent>(),
                r.GetProperty("wide").Deserialize<FieldEmbeddingFallback.Extent>(), r.GetProperty("baseline_tier").Deserialize<int?>() ?? 0)).ToArray();
            var results = reader.Embedding.Predict(frame, samples, null, default);
            Assert.Equal(records.Length, results.Length);
            bool replay = records[0].GetProperty("group").GetString() == "replay";
            Dictionary<string, FieldMark> live = [];
            if (replay)
            {
                var board = recognizer.Recognize(frame)!;
                bool android = records[0].GetProperty("android").GetBoolean();
                var marks = reader.ReadWithTrace(frame, board, true, true, default, null, android: android);
                var batch = marks.Select(FieldEmbeddingFallback.Sample.From).ToArray();
                if (busy == null || batch.Length > busy.Value.Batch.Length) busy = (frame, board, android, batch);
                var state = new LiveFieldState(new Dictionary<string, int>());
                state.Observe(board.Map.Id, 1, marks, 0);
                live = state.Roster.Units.ToDictionary(u => u.Mark.Slot.ToString(),
                    u => u.Mark with { StandaloneName = u.Name });
            }
            for (int i = 0; i < results.Length; i++)
            {
                var r = records[i];
                var p = results[i];
                foreach (int size in new[] { 96, 128 })
                {
                    var s = samples[i];
                    var crop = FieldEmbeddingFallback.Crop(frame.Color, frame.Width, frame.Height, size == 96 ? s.Normal : s.Wide, size);
                    string hash = Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(crop.AsSpan())));
                    Assert.Equal(r.GetProperty(size == 96 ? "normal_hash" : "wide_hash").GetString(), hash);
                }
                Assert.Equal(r.GetProperty("top1").GetString(), p.First);
                Assert.Equal(r.GetProperty("top2").GetString(), p.Second);
                Assert.Equal(r.GetProperty("tta").GetBoolean(), p.Tta);
                Assert.Equal(r.GetProperty("accepted").GetBoolean(), p.Accepted);
                maxCosine = Math.Max(maxCosine, Math.Abs(r.GetProperty("cosine").GetDouble()-p.Cosine));
                maxGap = Math.Max(maxGap, Math.Abs(r.GetProperty("gap").GetDouble()-p.Gap));
                string truth = r.GetProperty("truth").GetString()!;
                if (p.Accepted) Assert.Equal(truth, p.First);
                if (!replay) { if (p.Accepted) dev++; continue; }
                string? name = live.GetValueOrDefault(r.GetProperty("slot").GetString()!)?.StandaloneName;
                if (name != null && name != truth) wrong++;
                if (truth == "矩") continue; // The frozen gallery omits both of these labeled cells.
                count++;
                if (name == truth) current++;
                if (p.Accepted) standalone++;
                string? union = p.Accepted ? p.First : r.GetProperty("baseline_name").GetString();
                if (union != null) Assert.Equal(truth, union);
                if (union == truth) combined++;
            }
        }
        output.WriteLine($"max cosine error={maxCosine:G5}, gap error={maxGap:G5}; model={standalone}/{count}, archived union={combined}, current union={current}, wrong={wrong}, dev={dev}");
        Assert.InRange(maxCosine, 0, .0001);
        Assert.InRange(maxGap, 0, .0001);
        Assert.Equal((30, 20, 25, 1, 0), (count, standalone, combined, dev, wrong));
        Assert.True(current >= combined);
        var scene = busy!.Value;
        Assert.True(scene.Batch.Length >= 4);
        foreach (int n in new[] { 1, 4, scene.Batch.Length }.Distinct())
        {
            var batch = scene.Batch[..n];
            Measure($"mvp-v4 B{n}", () => reader.Embedding.Predict(scene.Frame, batch, null, default));
        }
        Measure($"full reader ({scene.Batch.Length} cells)", () => reader.Read(scene.Frame, scene.Board, true, true, android: scene.Android));

        void Measure(string label, Action action)
        {
            action();
            var times = new double[30];
            for (int i = 0; i < times.Length; i++)
            {
                var start = Stopwatch.GetTimestamp();
                action();
                times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            }
            Array.Sort(times);
            output.WriteLine($"{label} n=30 median={times[14]:F2}ms P95={times[28]:F2}ms");
        }
    }
}
