using System.Diagnostics;
using System.Numerics;
using System.Runtime.Intrinsics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace HongxueCompanion.Core.Services;

internal sealed class FieldEmbeddingFallback(string directory) : IDisposable
{
    private const int Size = 96, Dimensions = 256;
    private readonly Lazy<Model> _model = new(() => new Model(directory));
    private readonly object _gate = new();
    private bool _disabled;

    internal readonly record struct Extent(double Left, double Top, double Right, double Bottom);

    internal readonly record struct Sample(Extent Normal, Extent Wide, int Tier)
    {
        internal Sample(double x, double y, double pitch, int tier) : this(
            new(x-48*pitch, y-77*pitch, x+48*pitch, y+19*pitch),
            new(x-64*(1.5*pitch), y-64*(1.5*pitch), x+64*(1.5*pitch), y+64*(1.5*pitch)), tier) { }

        internal static Sample From(FieldMark mark)
        {
            double pitch = mark.Tile / 56;
            if (mark.ShapeCenter is { } center)
                return new(center.X, center.Y + 2 * pitch, pitch, mark.Tier);
            if (mark.Slot.Bench)
                return new(mark.Foot.X + .05 * mark.Tile, mark.Foot.Y + .039 * mark.Tile, pitch, mark.Tier);
            return new(mark.Foot.X + 6 * pitch, mark.Foot.Y + 12 * pitch, pitch, mark.Tier);
        }
    }

    internal readonly record struct Prediction(string? First, string? Second, double Cosine, double Gap, bool Accepted, bool Tta);

    internal void Fill(BmpPixels frame, List<FieldMark> marks, IReadOnlySet<string>? excluded,
        CancellationToken token, Dictionary<FieldSlot, SlotReading>? readings)
    {
        var pending = marks.Select((mark, index) => (mark, index)).Where(p => p.mark.StandaloneName == null).ToArray();
        if (pending.Length == 0) return;
        var clock = Stopwatch.StartNew();
        var predictions = Predict(frame, pending.Select(p => Sample.From(p.mark)).ToArray(), excluded, token);
        token.ThrowIfCancellationRequested();
        var hits = new List<string>();
        for (int i = 0; i < predictions.Length; i++)
        {
            if (!predictions[i].Accepted) continue;
            var (mark, index) = pending[i];
            string name = predictions[i].First!;
            marks[index] = mark with { StandaloneName = name };
            hits.Add($"{mark.Slot}={name}");
            if (readings != null && readings.TryGetValue(mark.Slot, out var reading) && reading.Decision != SlotReading.Uncertain)
                readings[mark.Slot] = reading with { Decision = $"{reading.Decision} · 二阶段补全 {name}" };
        }
        AppLogger.Info("FieldFallback", $"pending={pending.Length} hits={hits.Count} slots=[{string.Join(",", hits)}] " +
            $"tta={predictions.Count(p => p.Tta)} elapsedMs={clock.Elapsed.TotalMilliseconds:F1}");
    }

    internal Prediction[] Predict(BmpPixels frame, Sample[] samples, IReadOnlySet<string>? excluded, CancellationToken token)
    {
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            if (_disabled || samples.Length == 0) return [];
            try
            {
                return _model.Value.Predict(frame, samples, excluded, token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The optional model and its native runtime form one failure boundary.
                _disabled = true;
                if (_model.IsValueCreated) _model.Value.Session.Dispose();
                AppLogger.Warn("FieldFallback", $"已降级为规则识别 ({ex.GetType().Name}): {ex.Message}");
                return [];
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (!_disabled && _model.IsValueCreated) _model.Value.Session.Dispose();
            _disabled = true;
        }
    }

    private sealed class Model
    {
        internal readonly InferenceSession Session;
        private readonly float[] _bank;
        private readonly (string Name, int Tier)[] _classes;
        private readonly double[][] _views;
        private readonly double _gate, _cosineMin, _gapMin;

        internal Model(string directory)
        {
            // Pin the four calibrated artifacts together. Bit flips in a valid float or JSON
            // value can otherwise silently produce a different name at the frozen threshold.
            byte[] Read(string file, string sha256)
            {
                var bytes = File.ReadAllBytes(Path.Combine(directory, file));
                if (Convert.ToHexString(SHA256.HashData(bytes)) != sha256)
                    throw new InvalidDataException($"mvp-v3 checksum mismatch: {file}");
                return bytes;
            }
            using var meta = JsonDocument.Parse(Read("prototypes_meta.json", "34AC1FEC606C6AAC215123D96EBD115728061ECE3D539684FAF7C2FF1CF11ABE"));
            _classes = meta.RootElement.GetProperty("classes").EnumerateArray().Select(p =>
                (p.GetProperty("operator_name").GetString()!, p.GetProperty("tier").GetInt32())).ToArray();
            var bank = Read("prototypes.bin", "7C4C83767C9BA7ED15FD53498EC4C76D198F46ED4E04DA17A7E229A622EB2F91");
            _bank = new float[_classes.Length * Dimensions];
            Buffer.BlockCopy(bank, 0, _bank, 0, bank.Length);
            using var thresholds = JsonDocument.Parse(Read("blind_thresholds.json", "7A4307786E19D2E4A4891A8568D222567AD99916883C34C53E85542D3043F2EC"));
            var config = thresholds.RootElement;
            _gate = config.GetProperty("tta_gate").GetDouble();
            _views = config.GetProperty("views").Deserialize<double[][]>()!;
            var point = config.GetProperty("blind_threshold").GetProperty("tta/tier_soft");
            _cosineMin = point.GetProperty("cosine_min").GetDouble();
            _gapMin = point.GetProperty("gap_min").GetDouble();
            using var options = new SessionOptions { IntraOpNumThreads = 4, InterOpNumThreads = 1 };
            options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
            Session = new(Read("chibi_embed.onnx", "09539D7BF7ABBDDDF668054412154F94390ABFC42320057C44B3130004D9101E"), options);
        }

        internal Prediction[] Predict(BmpPixels frame, Sample[] samples, IReadOnlySet<string>? excluded, CancellationToken token)
        {
            var input = new DenseTensor<float>(new[] { samples.Length, 3, Size, Size });
            for (int i = 0; i < samples.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var s = samples[i];
                WriteRgb(Crop(frame.Color, frame.Width, frame.Height, s.Normal, Size), input, i);
            }
            var embeddings = Forward(input, token);
            var predictions = new Prediction[samples.Length];
            var refine = new List<int>();
            for (int i = 0; i < samples.Length; i++)
            {
                predictions[i] = Rank(embeddings.AsSpan(i * Dimensions, Dimensions), samples[i].Tier, excluded);
                if (predictions[i].Second != null && predictions[i].Gap < _gate) refine.Add(i);
            }
            if (refine.Count == 0) return predictions;
            var views = new DenseTensor<float>(new[] { refine.Count * _views.Length, 3, Size, Size });
            for (int j = 0; j < refine.Count; j++)
            {
                token.ThrowIfCancellationRequested();
                var s = samples[refine[j]];
                var wide = Crop(frame.Color, frame.Width, frame.Height, s.Wide, 128);
                for (int v = 0; v < _views.Length; v++)
                {
                    var view = _views[v];
                    double x = 64 + view[0]/1.5, y = 64 + view[1]/1.5, zoom = view[2];
                    var box = new Extent(x-48*zoom/1.5, y-77*zoom/1.5, x+48*zoom/1.5, y+19*zoom/1.5);
                    WriteRgb(Crop((px,py) => wide[py * 128 + px], 128, 128, box, Size), views, j * _views.Length + v);
                }
            }
            var extra = Forward(views, token);
            for (int j = 0; j < refine.Count; j++)
            {
                var embedding = embeddings.AsSpan(refine[j] * Dimensions, Dimensions);
                for (int k = 0; k < Dimensions; k++)
                {
                    float sum = 0;
                    for (int v = 0; v < _views.Length; v++) sum += extra[(j * _views.Length + v) * Dimensions + k];
                    embedding[k] += sum;
                }
                float norm = MathF.Sqrt(Dot(embedding, embedding));
                for (int k = 0; k < Dimensions; k++) embedding[k] /= norm;
                predictions[refine[j]] = Rank(embedding, samples[refine[j]].Tier, excluded) with { Tta = true };
            }
            return predictions;
        }

        private float[] Forward(DenseTensor<float> input, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using var options = new RunOptions();
            using var registration = token.Register(() => options.Terminate = true);
            try
            {
                using var result = Session.Run([NamedOnnxValue.CreateFromTensor("rgb", input)], ["embedding"], options);
                return result[0].AsTensor<float>().ToArray();
            }
            finally { token.ThrowIfCancellationRequested(); }
        }

        private Prediction Rank(ReadOnlySpan<float> embedding, int tier, IReadOnlySet<string>? excluded)
        {
            string? first = null, second = null;
            double best = double.NegativeInfinity, runnerUp = double.NegativeInfinity, cosine = 0;
            // Metadata rows are sorted by name. Strict comparisons preserve the reference tie order.
            for (int i = 0; i < _classes.Length;)
            {
                string name = _classes[i].Name;
                double score = double.NegativeInfinity, raw = 0;
                bool skip = excluded?.Contains(name) == true;
                do
                {
                    if (!skip)
                    {
                        float similarity = Dot(embedding, _bank.AsSpan(i * Dimensions, Dimensions));
                        double adjusted = similarity - (tier > 0 && tier != _classes[i].Tier ? .04 : 0);
                        if (adjusted > score) (score, raw) = (adjusted, similarity);
                    }
                } while (++i < _classes.Length && _classes[i].Name == name);
                if (score > best)
                {
                    (runnerUp, second) = (best, first);
                    (best, first, cosine) = (score, name, raw);
                }
                else if (score > runnerUp) (runnerUp, second) = (score, name);
            }
            double gap = best - runnerUp;
            return new(first, second, cosine, gap, second != null && cosine >= _cosineMin && gap >= _gapMin, false);
        }
    }

    private static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var sum = Vector<float>.Zero;
        for (int i = 0; i < Dimensions; i += Vector<float>.Count)
            sum += new Vector<float>(a[i..]) * new Vector<float>(b[i..]);
        return Vector.Sum(sum);
    }

    private static void WriteRgb(int[] rgb, DenseTensor<float> tensor, int batch)
    {
        var dst = tensor.Buffer.Span[(batch * 3 * rgb.Length)..];
        for (int i = 0; i < rgb.Length; i++)
        {
            dst[i] = (rgb[i] >> 16) / 255f;
            dst[i + rgb.Length] = ((rgb[i] >> 8) & 255) / 255f;
            dst[i + 2 * rgb.Length] = (rgb[i] & 255) / 255f;
        }
    }

    // Pillow EXTENT samples at pixel centres. Its cubic polynomial and final byte
    // truncation apply separately to the frame crop and to each view of the wide crop.
    internal static int[] Crop(Func<int,int,int> color, int width, int height, Extent box, int size)
    {
        static Vector256<double> Cubic(Vector256<double> a, Vector256<double> b, Vector256<double> c,
            Vector256<double> d, double t) => b + t * ((c-a) + t * (2*(a-b) + c-d + t*(b-a-c+d)));
        Vector256<double> Pixel(int sx, int sy)
        {
            int rgb = color(Math.Clamp(sx, 0, width-1), Math.Clamp(sy, 0, height-1));
            return Vector256.Create((double)(rgb >> 16), (rgb >> 8) & 255, rgb & 255, 0);
        }
        var result = new int[size * size];
        double left = box.Left, top = box.Top;
        int padX = Math.Max(0, (int)Math.Ceiling(-left)), padY = Math.Max(0, (int)Math.Ceiling(-top));
        left += padX;
        top += padY;
        double stepX = (box.Right + padX - left) / size;
        double stepY = (box.Bottom + padY - top) / size;
        // Cache the separable horizontal pass across neighbouring output scanlines.
        var rows = new Vector256<double>[4, size];
        int last = int.MinValue;
        for (int j = 0; j < size; j++)
        {
            double sy = (j + .5)*stepY + top - .5 - padY;
            int iy = (int)Math.Floor(sy);
            for (int row = Math.Max(iy-1, last + 1); row <= iy+2; row++)
                for (int i = 0; i < size; i++)
                {
                    double sx = (i + .5)*stepX + left - .5 - padX;
                    int ix = (int)Math.Floor(sx);
                    rows[row & 3,i] = Cubic(Pixel(ix-1,row), Pixel(ix,row), Pixel(ix+1,row), Pixel(ix+2,row), sx-ix);
                }
            last = iy+2;
            for (int i = 0; i < size; i++)
            {
                var rgb = Cubic(rows[(iy-1)&3,i], rows[iy&3,i], rows[(iy+1)&3,i], rows[(iy+2)&3,i], sy-iy);
                result[j*size+i] = Math.Clamp((int)rgb[0],0,255)<<16 |
                    Math.Clamp((int)rgb[1],0,255)<<8 | Math.Clamp((int)rgb[2],0,255);
            }
        }
        return result;
    }
}
