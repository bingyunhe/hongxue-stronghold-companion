using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Services;
using Xunit.Abstractions;

namespace HongxueCompanion.Tests.Services;

public class FieldEmbeddingFallbackTests(ITestOutputHelper output)
{
    private static readonly string Data = Path.Combine(AppContext.BaseDirectory, "data");
    private static readonly string Model = Path.Combine(Data, "model", "field");

    private sealed class LocalReplayFactAttribute : FactAttribute
    {
        public LocalReplayFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("ASPASSISTANT_FIELD_REPLAY_MANIFEST") == null)
                Skip = "Requires locally reviewed frames and mvp-v3 reference scores.";
        }
    }

    [Fact]
    public void MissingDirectoryLeavesRulesIntactAndCancellationPropagates()
    {
        using var model = new FieldEmbeddingFallback(Path.Combine(Model, "absent"));
        using var bitmap = new Bitmap(96, 96);
        var frame = BmpPixels.TryRead(ImageBytes.Encode(bitmap))!;
        var pending = new FieldMark(new(1, 2), 0, new(48, 77), [], null) { Tile = 56 };
        var known = pending with { Slot = new(2, 2), StandaloneName = "灰喉" };
        List<FieldMark> marks = [pending, known];
        model.Fill(frame, marks, null, default, null);
        model.Fill(frame, marks, null, default, null);
        Assert.Same(pending, marks[0]);
        Assert.Same(known, marks[1]);
        Assert.Throws<OperationCanceledException>(() => model.Fill(frame, marks, null, new(true), null));
    }

    [Fact]
    public void ExcludingTheWinningOperatorRemovesAllOfItsPrototypes()
    {
        using var model = new FieldEmbeddingFallback(Model);
        using var bitmap = new Bitmap(96, 96);
        var frame = BmpPixels.TryRead(ImageBytes.Encode(bitmap))!;
        FieldEmbeddingFallback.Sample[] samples = [new(48, 77, 1, 0)];
        var first = Assert.Single(model.Predict(frame, samples, null, default)).First!;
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

    [LocalReplayFact, Trait("Category", "LocalScreenshot")]
    public async Task FrozenReplayMatchesPythonAndMeasuresPendingBatches()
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
        (BmpPixels Frame, BoardMatch Board, bool Android, FieldEmbeddingFallback.Sample[] Pending)? busy = null;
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
                var rules = reader.ReadWithTrace(frame, board, true, true, default, null, android: android);
                var pending = rules.Where(m => m.StandaloneName == null).Select(FieldEmbeddingFallback.Sample.From).ToArray();
                if (busy == null || pending.Length > busy.Value.Pending.Length) busy = (frame, board, android, pending);
                var state = new LiveFieldState(new Dictionary<string, int>());
                state.Observe(board.Map.Id, 1, rules, 0);
                var frozen = state.Roster.Units.Where(u => u.Name != null).ToArray();
                state.FillPendingNames(reader.Embedding, frame, [], default);
                live = state.Roster.Units.ToDictionary(u => u.Mark.Slot.ToString(),
                    u => u.Mark with { StandaloneName = u.Name });
                Assert.All(frozen, u => Assert.Same(u, state.Roster.Units.Single(p => p.Id == u.Id)));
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
                string? union = r.GetProperty("baseline_name").GetString() ?? (p.Accepted ? p.First : null);
                if (union != null) Assert.Equal(truth, union);
                if (union == truth) combined++;
            }
        }
        output.WriteLine($"max cosine error={maxCosine:G5}, gap error={maxGap:G5}; model={standalone}/{count}, archived union={combined}, current union={current}, wrong={wrong}, dev={dev}");
        Assert.InRange(maxCosine, 0, .0001);
        Assert.InRange(maxGap, 0, .0001);
        Assert.Equal((30, 23, 25, 3, 0), (count, standalone, combined, dev, wrong));
        Assert.True(current >= combined);
        var scene = busy!.Value;
        Assert.True(scene.Pending.Length >= 4);
        foreach (int n in new[] { 1, 4, scene.Pending.Length }.Distinct())
        {
            var batch = scene.Pending[..n];
            Measure($"fallback B{n}", () => reader.Embedding.Predict(scene.Frame, batch, null, default));
        }
        Measure($"full reader ({scene.Pending.Length} pending)", () => reader.Read(scene.Frame, scene.Board, true, true, android: scene.Android));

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
