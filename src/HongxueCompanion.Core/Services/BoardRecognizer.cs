using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

public sealed record BoardMatch(GarrisonMap Map, BoardCamera Camera, double Score, double Margin)
{
    public BoardProjection? OverlayProjection { get; init; }
    internal BoardProjection? FieldProjection { get; init; }
    public BoardSide? Side { get; init; }
}

/// <summary>
/// Recognises which Garrison Protocol map is on screen, and whether the shop is folded or open, by
/// comparing per-cell colour samples against fingerprints from build_garrison_map_refs.py. All maps share
/// one camera, so a frame is sampled once per camera and compared with every map; the closest wins.
/// Sample points avoid the cell centre and top-left corner, where the board overlay draws.
/// </summary>
public sealed class BoardRecognizer
{
    // Must match build_garrison_map_refs.py.
    private const int FirstColumn = -1, LastColumn = 7, FirstRow = 0, LastRow = 4;
    private static readonly (double X, double Y)[] SamplePoints = [(0.32, 0.72), (0.72, 0.32)];
    private const double PatchRadius = 0.1;
    /// <summary>Per-sample colour distance cap, so a few covered cells (operators, markers) cannot dominate.</summary>
    private const double DistanceCap = 45;

    private readonly GarrisonBoardData _data;

    public BoardRecognizer(GarrisonBoardData data) => _data = data;

    /// <summary>Accept when the trimmed mean capped distance is at most this.</summary>
    public double MaxScore { get; init; } = 11;
    /// <summary>…and the best other map is at least this much further away.</summary>
    public double MinMargin { get; init; } = 5;

    public BoardMatch? Recognize(byte[] frame)
    {
        var pixels = BmpPixels.TryRead(frame);
        return pixels is null ? null : Recognize(pixels);
    }

    public BoardMatch? Recognize(BmpPixels pixels) => Recognize(pixels, out _);

    internal BoardMatch? Recognize(BmpPixels pixels, out BoardSide? side)
    {
        side = FindBossSide(pixels);
        return side is { } bossSide
            ? RecognizeBoss(pixels, bossSide) ?? (RecognizeStandard(pixels) is { } standard ? standard with { Side = side } : null)
            : RecognizeStandard(pixels);
    }

    private BoardMatch? RecognizeStandard(BmpPixels pixels)
    {
        if (_data.Fingerprints.Count == 0) return null;
        var samples = new Dictionary<BoardCamera, byte[][]>();
        foreach (var (camera, projection) in _data.Cameras)
            samples[camera] = Sample(pixels, projection);

        return MatchStandard(samples, false) ?? MatchStandard(samples, true);
    }

    private BoardMatch? MatchStandard(Dictionary<BoardCamera, byte[][]> samples, bool compensate)
    {
        var scored = new List<(GarrisonMap Map, BoardCamera Camera, double Score, double Trimmed)>();
        byte[][]? corrected = null;
        foreach (var map in _data.Maps)
        {
            if (!_data.Fingerprints.TryGetValue(map.Id, out var refs) || refs.Count == 0) continue;
            foreach (var (camera, sample) in samples)
            {
                // A map without a reference for this camera falls back to its other one (slightly worse match).
                var reference = refs.TryGetValue(camera, out var r) ? r : refs.Values.First();
                var observed = sample;
                if (compensate)
                {
                    if (ChannelRatios(sample, reference) is not { } correction) continue;
                    observed = Compensate(sample, correction, corrected ??= ColorBuffer(sample.Length));
                }
                var (full, trimmed) = Distance(observed, reference);
                scored.Add((map, camera, full, trimmed));
            }
        }
        if (scored.Count == 0) return null;
        // The full mean tells the maps apart (they differ on a few cells only); the trimmed mean decides whether
        // the frame is a board at all, so operators standing on cells do not make a correct match fail.
        var best = scored.MinBy(s => s.Score);
        if (best.Trimmed > MaxScore) return null;
        var rivals = scored.Where(s => s.Map.Id != best.Map.Id);
        double margin = rivals.Select(s => s.Score - best.Score).DefaultIfEmpty(double.MaxValue).Min();
        if (margin < MinMargin)
        {
            // A crowded board obscures the common floor. Compare terrain cells that distinguish the two maps.
            if (margin < MinMargin * .6 || !_data.Fingerprints[best.Map.Id].TryGetValue(best.Camera, out var reference))
                return null;
            var observed = samples[best.Camera];
            if (compensate)
                observed = Compensate(observed, ChannelRatios(observed, reference)!.Value, corrected!);
            foreach (var rival in rivals.Where(s => s.Score - best.Score < MinMargin))
            {
                if (rival.Camera != best.Camera || !_data.Fingerprints[rival.Map.Id].TryGetValue(best.Camera, out var other))
                    return null;
                int supporting = 0, opposing = 0;
                for (int cell = 0; cell < observed.Length; cell += SamplePoints.Length)
                {
                    int nearer = 0;
                    for (int i = cell; i < cell + SamplePoints.Length; i++)
                    {
                        double first = ColorDistance(observed[i], reference[i]), second = ColorDistance(observed[i], other[i]);
                        if (Math.Min(first, second) <= 20 && Math.Abs(first - second) >= 25)
                            nearer += Math.Sign(second - first);
                    }
                    if (nearer > 0) supporting++;
                    if (nearer < 0) opposing++;
                }
                if (supporting < 4 || supporting < 2 * opposing) return null;
            }
        }
        return new BoardMatch(best.Map, best.Camera, best.Trimmed, margin);
    }

    private BoardProjection? _pannedShop;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<BoardSide, (BoardProjection First, BoardProjection Second)> _bossProjections = new();

    private BoardMatch? RecognizeBoss(BmpPixels pixels, BoardSide side)
    {
        const BoardCamera camera = BoardCamera.Expanded;
        if (!_data.Cameras.TryGetValue(camera, out var projection)) return null;

        var (first, second) = _bossProjections.GetOrAdd(side, key => (Project(.029, 0, key), Project(.023, .0165, key)));
        var references = _data.Fingerprints.Where(pair => pair.Value.ContainsKey(camera))
            .Select(pair => (Id: pair.Key, Full: pair.Value[camera], Own: LeftSamples(pair.Value[camera]))).ToArray();
        var firstSample = Sample(pixels, first);
        var firstOwn = LeftSamples(firstSample);
        var secondSample = Sample(pixels, second);
        var secondOwn = LeftSamples(secondSample);
        return Match(false) ?? Match(true);

        BoardProjection Project(double offset, double skew, BoardSide key) =>
            new(new[] { (0d, 0d), (6d, 0d), (0d, 4d), (6d, 4d) }.Select(grid =>
        {
            var (x, y) = projection.Project(grid.Item1, grid.Item2);
            x += offset + skew * y;
            return (grid, (key == BoardSide.Right ? 1 - x : x, y));
        }).ToArray());

        BoardMatch? Match(bool compensate)
        {
            var a = MatchProjection(first, firstSample, firstOwn, compensate);
            var b = MatchProjection(second, secondSample, secondOwn, compensate);
            return b.Match is null || (a.Match is not null && a.Rank <= b.Rank) ? a.Match : b.Match;
        }

        (BoardMatch? Match, double Rank) MatchProjection(BoardProjection panned, byte[][] sample, byte[][] own, bool compensate)
        {
            byte[][]? corrected = null;
            var scores = references.Select(reference =>
            {
                bool desert = reference.Id.StartsWith("desert_", StringComparison.Ordinal);
                var observed = own;
                if (compensate)
                {
                    if (ChannelRatios(own, reference.Own) is not { } correction)
                        return (reference.Id, Full: double.MaxValue, Trimmed: double.MaxValue, Rank: double.MaxValue);
                    observed = Compensate(own, correction, corrected ??= ColorBuffer(own.Length));
                }
                var (full, trimmed) = Distance(observed, reference.Own, desert ? .36 : .48);
                return (reference.Id, Full: full, Trimmed: trimmed, Rank: full + trimmed);
            });
            if (compensate) scores = scores.Where(score => score.Rank < double.MaxValue);
            var scored = scores.OrderBy(score => score.Rank).ToArray();
            if (scored.Length < 2) return default;
            var best = scored[0];
            double margin = scored[1].Rank - best.Rank;
            bool desert = best.Id.StartsWith("desert_", StringComparison.Ordinal);
            bool snow = best.Id is "snow" or "snow_ice";
            if (!desert && !snow && best.Id is not ("palace" or "palace_arrows" or "city")) return default;
            if (margin < MinMargin) return default;
            double score = best.Trimmed;
            if (desert)
            {
                if (score > MaxScore + 4) return default;
            }
            else
            {
                var reference = references.First(r => r.Id == best.Id);
                var observed = compensate
                    ? Compensate(sample, ChannelRatios(own, reference.Own)!.Value, ColorBuffer(sample.Length))
                    : sample;
                if (score > MaxScore || Distance(observed, reference.Full, .55).Trimmed > MaxScore)
                {
                    if (!snow || !compensate || !HasSnowGate(pixels, panned)) return default;
                    // Operators can cover either the central terrain or the gate-side lanes.
                    // Compare both snow variants on exactly the same visible terrain region.
                    double TerrainScore(int firstColumn, int lastColumn)
                    {
                        var terrain = SnowLandmarks(sample, firstColumn, lastColumn);
                        double Error(byte[][] full)
                        {
                            var expected = SnowLandmarks(full, firstColumn, lastColumn);
                            return ChannelRatios(terrain, expected) is { } ratio
                                ? Distance(Compensate(terrain, ratio, ColorBuffer(terrain.Length)), expected).Trimmed
                                : double.MaxValue;
                        }
                        double candidate = Error(reference.Full);
                        return candidate <= MaxScore && !references.Any(r => r.Id != best.Id &&
                            (r.Id is "snow" or "snow_ice") && Error(r.Full) - candidate < MinMargin)
                            ? candidate : double.MaxValue;
                    }
                    score = TerrainScore(3, 5);
                    if (score > MaxScore) score = TerrainScore(0, 2);
                    if (score > MaxScore) return default;
                }
            }
            return (new(_data.Find(best.Id)!, camera, score, margin)
                { FieldProjection = panned, OverlayProjection = panned, Side = side }, best.Rank);
        }
    }

    private static byte[][] SnowLandmarks(byte[][] samples, int firstColumn, int lastColumn) => samples.Where((_, i) =>
    {
        int cell = i / SamplePoints.Length;
        int col = FirstColumn + cell % (LastColumn - FirstColumn + 1);
        return cell / (LastColumn - FirstColumn + 1) < 4 && (col == -1 || col >= firstColumn && col <= lastColumn);
    }).ToArray();

    private static bool HasSnowGate(BmpPixels pixels, BoardProjection projection)
    {
        var center = projection.Project(-.5, 3.5);
        double tile = Math.Abs(projection.Project(.5, 3.5).X - center.X) * pixels.Width;
        int cx = (int)(center.X * pixels.Width), cy = (int)(center.Y * pixels.Height);
        int step = Math.Max(1, (int)(tile / 48));
        // The blue gate has a wide cyan outline both above and near the tile centre.
        return HasOutline(-.95, -.45) && HasOutline(-.4, .15);

        bool HasOutline(double top, double bottom)
        {
            int lo = int.MaxValue, hi = int.MinValue;
            for (int y = cy + (int)(top * tile); y < cy + bottom * tile; y += step)
            for (int x = cx - (int)(.8 * tile); x < cx + .8 * tile; x += step)
            {
                int rgb = pixels.Color(x, y);
                int r = rgb >> 16, g = rgb >> 8 & 255, b = rgb & 255;
                if (g < 175 || b < 210 || b - r < 45 || g - r < 25) continue;
                lo = Math.Min(lo, x);
                hi = Math.Max(hi, x);
            }
            return hi >= lo && hi - lo >= tile * .55;
        }
    }

    private static byte[][] LeftSamples(byte[][] samples)
    {
        const int rowSamples = (LastColumn - FirstColumn + 1) * 2;
        return samples.Where((_, index) => index % rowSamples < 12).ToArray();
    }

    private static BoardSide? FindBossSide(BmpPixels pixels)
    {
        bool right = HasBar(65, 89), left = HasBar(11, 35);
        return right == left ? null : right ? BoardSide.Left : BoardSide.Right;

        bool HasBar(int first, int last)
        {
            int step = Math.Max(1, pixels.Width / 640);
            int matchedRows = 0;
            // The bar is opposite the blue gate. Short red stage markers and the
            // preparation controls cannot span the boss's health bar.
            for (int y = pixels.Height * 34 / 100; y < pixels.Height * 49 / 100; y += Math.Max(1, pixels.Height / 360))
            {
                int run = 0;
                for (int x = pixels.Width * first / 100; x < pixels.Width * last / 100; x += step)
                {
                    int rgb = pixels.Color(x, y);
                    int red = rgb >> 16, green = rgb >> 8 & 255, blue = rgb & 255;
                    run = red >= 150 && red * 5 >= green * 8 && red * 5 >= blue * 8 ? run + step : 0;
                    if (run >= pixels.Width * 12 / 100) break;
                }
                matchedRows = run >= pixels.Width * 12 / 100 ? matchedRows + 1 : 0;
                if (matchedRows == 2) return true;
            }
            return false;
        }
    }

    // The desert boss staging camera pans the board horizontally while leaving the shop fixed.
    // Only use this calibration for overlay drawing; operator and badge crops use their own camera model.
    internal BoardMatch? RecognizePannedDesertOverlay(BmpPixels pixels)
    {
        const BoardCamera camera = BoardCamera.Expanded;
        const string mapId = "desert_crates";
        if (!_data.Fingerprints.TryGetValue(mapId,out var target) || !target.TryGetValue(camera,out var reference)) return null;
        _pannedShop ??= new BoardProjection(new[] { (0d,0d),(6d,0d),(0d,4d),(6d,4d) }.Select(grid =>
        {
            var (x,y) = _data.Cameras[camera].Project(grid.Item1,grid.Item2);
            return (grid,(x + .023 + .0165*y,y));
        }).ToArray());
        var samples = Sample(pixels, _pannedShop);
        return Match(false) ?? Match(true);

        BoardMatch? Match(bool compensate)
        {
            // The boss covers several whole tiles. Require half the samples to agree AND a margin over every rival.
            byte[][]? corrected = null;
            var (full, trimmed) = Score(reference, .5);
            if (trimmed > MaxScore) return null;
            var rivals = _data.Fingerprints.Where(kv => kv.Key != mapId && kv.Value.ContainsKey(camera))
                .Select(kv => Score(kv.Value[camera], KeptShare).Full);
            if (compensate) rivals = rivals.Where(score => score < double.MaxValue);
            double margin = rivals.DefaultIfEmpty(0).Min() - full;
            return margin < MinMargin ? null : new BoardMatch(_data.Find(mapId)!, camera, trimmed, margin) { OverlayProjection = _pannedShop };

            (double Full, double Trimmed) Score(byte[][] target, double keptShare)
            {
                if (!compensate) return Distance(samples, target, keptShare);
                return ChannelRatios(samples, target) is { } correction
                    ? Distance(Compensate(samples, correction, corrected ??= ColorBuffer(samples.Length)), target, keptShare)
                    : (double.MaxValue, double.MaxValue);
            }
        }
    }

    private static (double R, double G, double B)? ChannelRatios(byte[][] observed, byte[][] reference)
    {
        const int minimumSamples = 8;
        int length = Math.Min(observed.Length, reference.Length);
        Span<double> ratios = stackalloc double[length];
        Span<double> medians = stackalloc double[3];
        for (int channel = 0; channel < medians.Length; channel++)
        {
            int count = 0;
            for (int i = 0; i < length; i++)
            {
                int value = reference[i][channel];
                if (value >= 16) ratios[count++] = (double)observed[i][channel] / value;
            }
            if (count < minimumSamples) return null;
            ratios[..count].Sort();
            double median = (ratios[(count - 1) / 2] + ratios[count / 2]) / 2;
            if (median < .58 || median > 1.35) return null;
            medians[channel] = median;
        }
        double min = Math.Min(medians[0], Math.Min(medians[1], medians[2]));
        double max = Math.Max(medians[0], Math.Max(medians[1], medians[2]));
        return max / min <= 1.25 ? (medians[0], medians[1], medians[2]) : null;
    }

    private static byte[][] ColorBuffer(int length)
    {
        var buffer = new byte[length][];
        for (int i = 0; i < length; i++) buffer[i] = new byte[3];
        return buffer;
    }

    private static byte[][] Compensate(byte[][] samples, (double R, double G, double B) ratios, byte[][] corrected)
    {
        for (int i = 0; i < samples.Length; i++)
        {
            var rgb = samples[i];
            var result = corrected[i];
            result[0] = Scale(rgb[0], ratios.R);
            result[1] = Scale(rgb[1], ratios.G);
            result[2] = Scale(rgb[2], ratios.B);
        }
        return corrected;

        static byte Scale(byte value, double ratio) => (byte)Math.Clamp(Math.Round(value / ratio), 0, 255);
    }

    private static byte[][] Sample(BmpPixels px, BoardProjection projection)
    {
        var result = new List<byte[]>();
        for (int r = FirstRow; r <= LastRow; r++)
            for (int c = FirstColumn; c <= LastColumn; c++)
                foreach (var (sx, sy) in SamplePoints)
                {
                    var (x, y) = projection.Project(c + sx, r + sy);
                    var (x2, _) = projection.Project(c + sx + PatchRadius, r + sy);
                    int rad = Math.Max(2, (int)(Math.Abs(x2 - x) * px.Width));
                    result.Add(px.Mean((int)(x * px.Width), (int)(y * px.Height), rad));
                }
        return result.ToArray();
    }

    /// <summary>
    /// Mean distance over all samples, and over the closest <see cref="KeptShare"/> of them. Deployed operators cover whole
    /// cells and their badges and effects extend into adjacent samples, so the worst samples are dropped instead of letting
    /// them push a correct match over <see cref="MaxScore"/>; a wrong map still differs on most cells.
    /// </summary>
    private static (double Full, double Trimmed) Distance(byte[][] a, byte[][] b, double keptShare = KeptShare)
    {
        int n = Math.Min(a.Length, b.Length);
        if (n == 0) return (double.MaxValue, double.MaxValue);
        var d = new double[n];
        for (int i = 0; i < n; i++)
        {
            d[i] = Math.Min(ColorDistance(a[i], b[i]), DistanceCap);
        }
        double total = d.Sum();
        Array.Sort(d);
        int keep = Math.Max(1, (int)(n * keptShare));
        double sum = 0;
        for (int i = 0; i < keep; i++) sum += d[i];
        return (total / n, sum / keep);
    }

    private static double ColorDistance(byte[] a, byte[] b)
    {
        int r = a[0] - b[0], g = a[1] - b[1], blue = a[2] - b[2];
        return Math.Sqrt(r * r + g * g + blue * blue);
    }

    /// <summary>Share of samples kept by <see cref="Distance"/>.</summary>
    private const double KeptShare = 0.6;
}

/// <summary>
/// Keeps the board overlay steady: a new map / camera must be seen twice in a row before it replaces the
/// current one, and the board is dropped only after several frames without a match (menus, battle effects).
/// </summary>
public sealed class BoardMatchStabilizer
{
    private BoardMatch? _pending;
    private int _misses;

    public int MissesBeforeClear { get; init; } = 4;
    public BoardMatch? Current { get; private set; }

    /// <summary>Feeds one frame's result; returns true when <see cref="Current"/> changed.</summary>
    public bool Observe(BoardMatch? match)
    {
        if (match is null)
        {
            _pending = null;
            if (Current is null || ++_misses < MissesBeforeClear) return false;
            Current = null;
            return true;
        }
        _misses = 0;
        if (Same(match, Current)) { _pending = null; return false; }
        // The panned boss match already passed independent terrain and health-bar checks.
        bool confirmedBoss = match.FieldProjection is not null && match.Side is not null &&
            match.Score <= 15 && match.Margin >= 5;
        if (confirmedBoss || Same(match, _pending))
        {
            Current = match;
            _pending = null;
            return true;
        }
        _pending = match;
        return false;
    }

    public void Reset()
    {
        _pending = null;
        _misses = 0;
        Current = null;
    }

    private static bool Same(BoardMatch? a, BoardMatch? b) =>
        a is not null && b is not null && a.Map.Id == b.Map.Id && a.Camera == b.Camera &&
        a.OverlayProjection == b.OverlayProjection && a.Side == b.Side;
}

/// <summary>Direct pixel access to the uncompressed 24/32-bit BMP frames produced by ScreenCaptureService.</summary>
public sealed class BmpPixels
{
    private readonly byte[] _data;
    private readonly int _offset, _stride, _bytesPerPixel;
    private readonly bool _bottomUp;

    private BmpPixels(byte[] data, int offset, int width, int height, int stride, int bpp, bool bottomUp)
    {
        _data = data; _offset = offset; Width = width; Height = height;
        _stride = stride; _bytesPerPixel = bpp; _bottomUp = bottomUp;
    }

    public int Width { get; }
    public int Height { get; }
    internal byte[] EncodedFrame => _data;

    public static BmpPixels? TryRead(byte[] data)
    {
        if (data.Length < 54 || data[0] != (byte)'B' || data[1] != (byte)'M') return null;
        int offset = BitConverter.ToInt32(data, 10);
        int width = BitConverter.ToInt32(data, 18);
        int rawHeight = BitConverter.ToInt32(data, 22);
        int bits = BitConverter.ToInt16(data, 28);
        int compression = BitConverter.ToInt32(data, 30);
        if (bits is not (24 or 32) || compression is not (0 or 3) || width <= 0 || rawHeight == 0) return null;
        int bpp = bits / 8;
        int stride = (width * bpp + 3) & ~3;
        int height = Math.Abs(rawHeight);
        if (offset + (long)stride * height > data.Length) return null;
        return new BmpPixels(data, offset, width, height, stride, bpp, rawHeight > 0);
    }

    internal int Color(int x, int y)
    {
        int i = _offset + (_bottomUp ? Height - 1 - y : y) * _stride + x * _bytesPerPixel;
        return _data[i+2] << 16 | _data[i+1] << 8 | _data[i];
    }

    internal bool SameRegion(BmpPixels other, int left, int top, int right, int bottom)
    {
        if (Width != other.Width || Height != other.Height || _bytesPerPixel != other._bytesPerPixel) return false;
        left = Math.Clamp(left, 0, Width);
        int bytes = (Math.Clamp(right, left, Width) - left) * _bytesPerPixel;
        int end = Math.Min(bottom, Height);
        if (bytes == 0 || end <= Math.Max(0, top)) return false;
        for (int y = Math.Max(top, 0); y < end; y++)
        {
            int offset = _offset + (_bottomUp ? Height - 1 - y : y) * _stride + left * _bytesPerPixel;
            int otherOffset = other._offset + (other._bottomUp ? Height - 1 - y : y) * other._stride + left * _bytesPerPixel;
            if (!_data.AsSpan(offset, bytes).SequenceEqual(other._data.AsSpan(otherOffset, bytes))) return false;
        }
        return true;
    }

    internal byte[] RegionDigest(int left,int top,int right,int bottom)
    {
        left=Math.Max(left,0); right=Math.Min(right,Width);
        using var hash=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        for (int y=Math.Max(top,0);y<Math.Min(bottom,Height);y++)
        {
            int offset=_offset+(_bottomUp?Height-1-y:y)*_stride+left*_bytesPerPixel;
            hash.AppendData(_data,offset,(right-left)*_bytesPerPixel);
        }
        return hash.GetHashAndReset();
    }

    internal int Gray(int x, int y)
    {
        int i = _offset + (_bottomUp ? Height - 1 - y : y) * _stride + x * _bytesPerPixel;
        return (_data[i]*29 + _data[i+1]*150 + _data[i+2]*77) >> 8;
    }

    /// <summary>Mean RGB of the square patch around (x, y), clipped to the image.</summary>
    public byte[] Mean(int x, int y, int radius)
    {
        long r = 0, g = 0, b = 0, n = 0;
        for (int yy = Math.Max(0, y - radius); yy <= Math.Min(Height - 1, y + radius); yy++)
        {
            int row = _offset + (_bottomUp ? Height - 1 - yy : yy) * _stride;
            for (int xx = Math.Max(0, x - radius); xx <= Math.Min(Width - 1, x + radius); xx++)
            {
                int i = row + xx * _bytesPerPixel;
                b += _data[i]; g += _data[i + 1]; r += _data[i + 2]; n++;
            }
        }
        return n == 0 ? [0, 0, 0] : [(byte)(r / n), (byte)(g / n), (byte)(b / n)];
    }
}
