using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

public sealed record BoardMatch(GarrisonMap Map, BoardCamera Camera, double Score, double Margin)
{
    public BoardProjection? OverlayProjection { get; init; }
    internal BoardProjection? FieldProjection { get; init; }
    public BoardSide? Side { get; init; }
    internal bool HasBossBar { get; init; }
    internal bool FixedBench { get; init; }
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
    private const double TerrainColorDistance = 20;

    private readonly GarrisonBoardData _data;

    public BoardRecognizer(GarrisonBoardData data) => _data = data;

    internal GarrisonMap? KnownMap { get; private init; }

    // Some variants share enough floor to pass the trimmed limit. Cache their references once
    // so the full score can still distinguish them without a new map search.
    private readonly Dictionary<BoardCamera, List<byte[][]>> _similar = new();

    // A small exposed lane can be shared even when the full fingerprints are very different.
    private IReadOnlyList<GarrisonMap>? _variants;

    internal BoardRecognizer? ForMapId(string id) => _data.Find(id) is { } map ? ForMap(map) : null;

    internal BoardRecognizer ForMap(GarrisonMap map)
    {
        var reader = new BoardRecognizer(_data) { KnownMap = map, MaxScore = ViewMaxScore, MinMargin = MinMargin };
        string family = map.Id.Split('_')[0];
        reader._variants = _data.Maps.Where(m => m.Id == family || m.Id.StartsWith(family + "_", StringComparison.Ordinal)).ToArray();
        if (!_data.Fingerprints.TryGetValue(map.Id, out var own)) return reader;
        foreach (var (camera, reference) in own)
        {
            var similar = new List<byte[][]>();
            foreach (var other in _data.Fingerprints.Values)
                if (other != own && other.TryGetValue(camera, out var rival) && Distance(reference, rival).Trimmed <= ViewMaxScore)
                    similar.Add(rival);
            reader._similar[camera] = similar;
        }
        return reader;
    }

    /// <summary>Accept when the trimmed mean capped distance is at most this.</summary>
    public double MaxScore { get; init; } = 11.5;
    // The extra half point applies only to ordinary map discovery.
    private double ViewMaxScore => Math.Min(MaxScore, 11);
    /// <summary>…and the best other map is at least this much further away.</summary>
    public double MinMargin { get; init; } = 5;

    public BoardMatch? Recognize(byte[] frame)
    {
        var pixels = BmpPixels.TryRead(frame);
        return pixels is null ? null : Recognize(pixels);
    }

    public BoardMatch? Recognize(BmpPixels pixels) => Recognize(pixels, out _);

    internal BoardMatch? Recognize(BmpPixels pixels, out BoardSide? side, bool review = false)
    {
        side = FindBossSide(pixels);
        if (side is { } bossSide)
        {
            // Prefer visible lanes when available: a crowded desert can pass the heavily
            // trimmed health-bar check on the wrong pan.
            var boss = RecognizeBossTerrain(pixels, bossSide) ?? RecognizeBoss(pixels, bossSide);
            if (boss != null) return boss with { HasBossBar = true };
        }
        var match = RecognizeStandard(pixels, strict: review || side != null, allowTerrain: side == null);
        return match == null || side == null ? match : match with { Side = side };
    }

    private BoardMatch? RecognizeStandard(BmpPixels pixels, bool strict, bool allowTerrain)
    {
        if (_data.Fingerprints.Count == 0) return null;
        // Check the displaced gate before sampling two standard views that cannot
        // describe this camera. Never accept a second gate as evidence for a mirror.
        if (allowTerrain)
        {
            bool open = _data.Cameras.ContainsKey(BoardCamera.Expanded) && HasBlueGate(pixels, RightView(BoardCamera.Expanded));
            bool folded = _data.Cameras.ContainsKey(BoardCamera.Collapsed) && HasBlueGate(pixels, RightView(BoardCamera.Collapsed));
            if (open || folded)
            {
                var camera = open ? BoardCamera.Expanded : BoardCamera.Collapsed;
                if (open != folded && RecognizeBossTerrain(pixels, null, shifted: camera) is { } shifted)
                    return shifted;
                allowTerrain = false;
            }
        }
        var samples = new Dictionary<BoardCamera, byte[][]>();
        foreach (var (camera, projection) in _data.Cameras)
            samples[camera] = Sample(pixels, projection);

        double limit = strict ? ViewMaxScore : MaxScore;
        var direct = MatchStandard(samples, false, limit, out var ambiguous);
        // A boss can shift the projection. Never infer the ordinary locked view from
        // colour compensation alone in a strict check. Boss projections have their own calibration.
        if (direct == null && (!strict || KnownMap == null))
        {
            direct = MatchStandard(samples, true, limit, out var correctedAmbiguous, calibrate: !strict);
            ambiguous |= correctedAmbiguous;
        }
        if (direct != null || ambiguous || !allowTerrain)
        {
            // The ordinary folded shop shares this gate. Only attach a side in
            // boss review or when the shop is replaced by spectator controls.
            if (allowTerrain && direct is { Camera: BoardCamera.Collapsed } && (strict || BoardControls(pixels).Spectating) &&
                HasBlueGate(pixels, _data.Cameras[direct.Camera]) &&
                !HasBlueGate(pixels, MirroredCollapsed))
                return direct with { Side = BoardSide.Left };
            return direct;
        }

        return RecognizeBossTerrain(pixels, null, samples.GetValueOrDefault(BoardCamera.Collapsed));
    }

    private BoardMatch? MatchStandard(Dictionary<BoardCamera, byte[][]> samples, bool compensate, double limit,
        out bool ambiguous, bool calibrate = false)
    {
        ambiguous = false;
        var scored = new List<(GarrisonMap Map, BoardCamera Camera, double Score, double Trimmed)>();
        byte[][]? corrected = null;
        IReadOnlyList<GarrisonMap> candidates = KnownMap is { } known ? [known] : _data.Maps;
        foreach (var map in candidates)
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
        (double R, double G, double B)? bestCorrection = null;
        if (best.Trimmed > limit)
        {
            double keptShare = KnownMap == null ? KeptShare : LockedCalibrationKeptShare;
            // Even with every discarded point at the distance cap, a passing board's full mean
            // cannot exceed this bound. Only retry frames already within that range.
            if (!calibrate || best.Score > limit * keptShare + DistanceCap * (1 - keptShare)) return null;
            var buffer = corrected!;
            int keep = (int)(buffer.Length * keptShare);
            var colors = new byte[keep][];
            var targets = new byte[keep][];
            for (int i = 0; i < scored.Count; i++)
            {
                var candidate = scored[i];
                var references = _data.Fingerprints[candidate.Map.Id];
                var reference = references.GetValueOrDefault(candidate.Camera) ?? references.Values.First();
                var correction = Calibrate(samples[candidate.Camera], reference, buffer, colors, targets);
                // An invalid correction cannot win, but dropping its old score could inflate the margin.
                if (correction != null)
                {
                    var (full, trimmed) = Distance(buffer, reference, keptShare);
                    scored[i] = (candidate.Map, candidate.Camera, full, trimmed);
                }
                if (i > 0 && scored[i].Score >= best.Score) continue;
                best = scored[i];
                bestCorrection = correction;
            }
            if (bestCorrection == null || best.Trimmed > limit) return null;
        }
        if (KnownMap != null)
        {
            // Partial terrain must not break a tie between two otherwise valid cameras.
            if (scored.Any(s => s.Camera != best.Camera && s.Score - best.Score < MinMargin))
            {
                ambiguous = true;
                return null;
            }
            // Reject a clearly better matching variant, never reassign the locked identity.
            if (_similar.TryGetValue(best.Camera, out var similar) && similar.Count > 0)
            {
                var observed = samples[best.Camera];
                if (compensate)
                {
                    var reference = _data.Fingerprints[KnownMap.Id][best.Camera];
                    observed = Compensate(observed, bestCorrection ?? ChannelRatios(observed, reference)!.Value, corrected!);
                }
                foreach (var rival in similar)
                {
                    double rivalScore = Distance(observed, rival).Full;
                    if (rivalScore + MinMargin <= best.Score) return null;
                    // Half the samples can be common floor. Only accept a calibrated
                    // locked view if no cached variant fits the full frame better.
                    if (bestCorrection != null && rivalScore < best.Score) return null;
                }
            }
            return new BoardMatch(KnownMap, best.Camera, best.Trimmed, 0);
        }
        var rivals = scored.Where(s => s.Map.Id != best.Map.Id);
        double margin = rivals.Select(s => s.Score - best.Score).DefaultIfEmpty(double.MaxValue).Min();
        if (margin < MinMargin)
        {
            // A crowded board obscures the common floor. Compare terrain cells that distinguish the two maps.
            if (margin < MinMargin * .6 || !_data.Fingerprints[best.Map.Id].TryGetValue(best.Camera, out var reference))
                return null;
            var observed = samples[best.Camera];
            if (compensate)
                observed = Compensate(observed, bestCorrection ?? ChannelRatios(observed, reference)!.Value, corrected!);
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
                        if (Math.Min(first, second) <= TerrainColorDistance && Math.Abs(first - second) >= 25)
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

    private static (double R, double G, double B)? Calibrate(byte[][] sample, byte[][] reference,
        byte[][] corrected, byte[][] colors, byte[][] targets)
    {
        // Rank the corrected colours, but always estimate and apply gains to the original pixels.
        if (ChannelRatios(sample, reference) is not { } ratios) return null;
        Span<(double Distance, int Index)> order = stackalloc (double, int)[sample.Length];
        for (int pass = 0; pass < 2; pass++)
        {
            Compensate(sample, ratios, corrected);
            for (int i = 0; i < sample.Length; i++) order[i] = (ColorDistance(corrected[i], reference[i]), i);
            order.Sort();
            for (int i = 0; i < colors.Length; i++)
            {
                int index = order[i].Index;
                colors[i] = sample[index];
                targets[i] = reference[index];
            }
            if (ChannelRatios(colors, targets) is not { } next) return null;
            ratios = next;
        }
        Compensate(sample, ratios, corrected);
        return ratios;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<BoardSide,
        (BoardProjection First, BoardProjection Second, BoardProjection Badges)> _bossProjections = new();
    private BoardProjection? _mirroredCollapsed;
    private BoardProjection? _rightExpanded, _rightCollapsed;
    private BoardProjection MirroredCollapsed => LazyInitializer.EnsureInitialized(ref _mirroredCollapsed,
        () => Pan(_data.Cameras[BoardCamera.Collapsed], 0, 0, BoardSide.Right));

    // The right battlefield with a mobile boss is offset from the mirrored camera.
    // The bench stays in screen coordinates when the battlefield moves.
    private BoardProjection RightView(BoardCamera camera) => camera == BoardCamera.Expanded
        ? LazyInitializer.EnsureInitialized(ref _rightExpanded, () => Pan(_data.Cameras[camera], .105, 0, BoardSide.Right))
        : LazyInitializer.EnsureInitialized(ref _rightCollapsed, () => Pan(_data.Cameras[camera], .062, 0, BoardSide.Right));

    private static BoardProjection Pan(BoardProjection projection, double offset, double skew, BoardSide side) =>
        new(new[] { (0d, 0d), (6d, 0d), (0d, 4d), (6d, 4d) }.Select(grid =>
        {
            var (x, y) = projection.Project(grid.Item1, grid.Item2);
            x += offset + skew * y;
            return (grid, (side == BoardSide.Right ? 1 - x : x, y));
        }).ToArray());

    private (BoardProjection First, BoardProjection Second, BoardProjection Badges) BossProjections(BoardSide side) =>
        _bossProjections.GetOrAdd(side, key =>
        {
            var projection = _data.Cameras[BoardCamera.Expanded];
            // Before the health bar appears, badges follow the horizontal pan without the floor's skew.
            return (Pan(projection, .029, 0, key), Pan(projection, .023, .0165, key), Pan(projection, .023, 0, key));
        });

    private BoardMatch? RecognizeBoss(BmpPixels pixels, BoardSide side)
    {
        const BoardCamera camera = BoardCamera.Expanded;
        if (!_data.Cameras.ContainsKey(camera)) return null;

        var (first, second, _) = BossProjections(side);
        var references = (_variants ?? _data.Maps)
            .Where(map => _data.Fingerprints.TryGetValue(map.Id, out var refs) && refs.ContainsKey(camera))
            .Select(map => (map.Id, Full: _data.Fingerprints[map.Id][camera]))
            .Select(r => (r.Id, r.Full, Own: LeftSamples(r.Full))).ToArray();
        var firstSample = Sample(pixels, first);
        var firstOwn = LeftSamples(firstSample);
        var secondSample = Sample(pixels, second);
        var secondOwn = LeftSamples(secondSample);
        return Match(false) ?? Match(true);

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
            if (scored.Length == 0) return default;
            var best = scored[0];
            if (KnownMap != null && best.Id != KnownMap.Id) return default;
            double margin = 0;
            if (KnownMap == null)
            {
                if (scored.Length < 2) return default;
                margin = scored[1].Rank - best.Rank;
                if (margin < MinMargin) return default;
            }
            bool desert = best.Id.StartsWith("desert_", StringComparison.Ordinal);
            bool snow = best.Id is "snow" or "snow_ice";
            if (!desert && !snow && best.Id is not ("palace" or "palace_arrows" or "city")) return default;
            double score = best.Trimmed;
            if (desert)
            {
                if (score > ViewMaxScore + 4) return default;
            }
            else
            {
                var reference = references.First(r => r.Id == best.Id);
                var observed = compensate
                    ? Compensate(sample, ChannelRatios(own, reference.Own)!.Value, ColorBuffer(sample.Length))
                    : sample;
                if (score > ViewMaxScore || Distance(observed, reference.Full, .55).Trimmed > ViewMaxScore)
                    return default;
            }
            return (new(KnownMap ?? _data.Find(best.Id)!, camera, score, margin)
                { FieldProjection = panned, OverlayProjection = panned, Side = side }, best.Rank);
        }
    }

    private static byte[][] GateAndLanes(byte[][] samples, int firstColumn, int lastColumn) => samples.Where((_, i) =>
    {
        int cell = i / SamplePoints.Length;
        int col = FirstColumn + cell % (LastColumn - FirstColumn + 1);
        return cell / (LastColumn - FirstColumn + 1) < 4 && (col == -1 || col >= firstColumn && col <= lastColumn);
    }).ToArray();

    // Sample the eye and return arrow, never the text to the right of the eye.
    // Both shop states retain the white folded ribbon beside the shopkeeper.
    internal static (bool Shop, bool Spectating) BoardControls(BmpPixels pixels)
    {
        int Luma(int x, int y) => pixels.Gray(x * pixels.Width / 1280, y * pixels.Height / 720);
        int bar = (Luma(495, 616) + Luma(533, 616)) / 2;
        bool eye = Luma(505, 616) > bar + 32 && Luma(525, 616) > bar + 32 &&
            Luma(515, 616) > bar + 32 && Math.Abs(Luma(515, 604) - bar) < 18 &&
            Math.Abs(Luma(515, 629) - bar) < 18;
        bool arrow = Luma(30, 150) > 160 && Luma(68, 150) > 160 && Luma(28, 179) > 160 &&
            Luma(44, 158) < 115 && Luma(56, 160) < 115 && Luma(51, 174) < 115;
        bool shop = Luma(1142, 639) > 170 && Luma(1138, 651) > 190 && Luma(1142, 670) > 140 &&
            Luma(1162, 660) < 90 && Luma(1136, 627) < 100 && Luma(1139, 688) < 100;
        return (shop && !eye && !arrow, !shop && eye && arrow);
    }

    private static bool HasBlueGate(BmpPixels pixels, BoardProjection projection)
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
            for (int y = Math.Max(0, cy + (int)(top * tile)); y < Math.Min(pixels.Height, cy + bottom * tile); y += step)
            for (int x = Math.Max(0, cx - (int)(.8 * tile)); x < Math.Min(pixels.Width, cx + .8 * tile); x += step)
            {
                int rgb = pixels.Color(x, y);
                int r = rgb >> 16, g = rgb >> 8 & 255, b = rgb & 255;
                if (g < 175 || b < 210 || b - r < 45 || g - r < 25) continue;
                lo = Math.Min(lo, x);
                hi = Math.Max(hi, x);
            }
            // A gate from the ordinary camera can overlap one edge of the panned search box.
            return lo <= cx - tile * .2 && hi >= cx + tile * .2 && hi - lo >= tile * .55;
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

    private static readonly (int First, int Last)[] TerrainLanes = [(0, 5), (0, 2), (3, 5), (4, 5)];

    // A full formation and the boss can hide most of the floor, even before the health bar appears.
    // Require one unambiguous gate and compare all variants on the same exposed terrain.
    private BoardMatch? RecognizeBossTerrain(BmpPixels pixels, BoardSide? barSide, byte[][]? collapsedSamples = null,
        BoardCamera? shifted = null)
    {
        BoardMatch? best = null;
        double bestRank = double.MaxValue;
        if (_data.Cameras.ContainsKey(BoardCamera.Expanded))
        {
            var left = BossProjections(BoardSide.Left);
            var right = BossProjections(BoardSide.Right);
            bool openLeft = HasBlueGate(pixels, left.First) || HasBlueGate(pixels, left.Second);
            bool openRight = HasBlueGate(pixels, right.First) || HasBlueGate(pixels, right.Second);
            if (shifted != null && (openLeft || openRight || HasBlueGate(pixels, _data.Cameras[BoardCamera.Expanded])))
                return null;
            if (openLeft != openRight)
            {
                var side = openLeft ? BoardSide.Left : BoardSide.Right;
                var view = openLeft ? left : right;
                Check(BoardCamera.Expanded, side, view.First, view.First);
                Check(BoardCamera.Expanded, side, view.Second, barSide.HasValue ? view.Second : view.Badges);
            }
        }
        if (_data.Cameras.TryGetValue(BoardCamera.Collapsed, out var collapsed))
        {
            var mirrored = MirroredCollapsed;
            bool left = HasBlueGate(pixels, collapsed), right = HasBlueGate(pixels, mirrored);
            if (shifted != null && (left || right)) return null;
            if (left != right)
            {
                var view = left ? collapsed : mirrored;
                Check(BoardCamera.Collapsed, left ? BoardSide.Left : BoardSide.Right, view, view);
            }
        }
        if (shifted is { } camera)
        {
            var floor = RightView(camera);
            Check(camera, BoardSide.Right, floor, floor);
        }
        // A different variant must win a complete discovery check to contradict the lock.
        return KnownMap == null || best?.Map.Id == KnownMap.Id ? best : null;

        void Check(BoardCamera camera, BoardSide side, BoardProjection floor, BoardProjection field)
        {
            if (barSide != null && barSide != side) return;
            bool standard = floor == _data.Cameras[camera];
            var samples = standard && collapsedSamples != null ? collapsedSamples : Sample(pixels, floor);
            var maps = _variants ?? _data.Maps;
            var own = GateAndLanes(samples, 0, 5);
            byte[][]? correctedOwn = null;
            foreach (var (first, last) in TerrainLanes)
            {
                bool partial = (first, last) != (0, 5);
                var terrain = partial ? GateAndLanes(samples, first, last) : own;
                var corrected = ColorBuffer(terrain.Length);
                int keep = (int)(terrain.Length * LockedCalibrationKeptShare);
                var colors = new byte[keep][];
                var targets = new byte[keep][];
                // A lower distance alone can only veto a candidate in the same lane.
                double laneRank = bestRank;
                BoardMatch? laneMatch = null;
                foreach (var map in maps)
                {
                    if (Reference(map) is not { } reference) continue;
                    var expected = GateAndLanes(reference, first, last);
                    if (Calibrate(terrain, expected, corrected, colors, targets) is not { } ratios) continue;
                    var (full, trimmed) = Distance(corrected, expected, .48);
                    double limit = map.Id.StartsWith("desert_", StringComparison.Ordinal) ? ViewMaxScore + 4 : ViewMaxScore;
                    if (trimmed > limit || full + trimmed >= laneRank) continue;

                    laneRank = full + trimmed;
                    laneMatch = null;
                    double margin = Margin(map, corrected, expected, first, last);
                    if (margin < (shifted == null && map.Id == KnownMap?.Id ? 0 : MinMargin)) continue;
                    if (partial)
                    {
                        // Keep the exposed lane's calibration when the rest of the floor is covered.
                        var observed = Compensate(own, ratios, correctedOwn ??= ColorBuffer(own.Length));
                        if (Margin(map, observed, GateAndLanes(reference, 0, 5), 0, 5) < 0) continue;
                    }
                    // Projection overrides signal a pan or mirror to both the overlay and badge reader.
                    laneMatch = new(map, camera, trimmed, KnownMap == null ? margin : 0)
                        { Side = side, OverlayProjection = standard ? null : floor, FieldProjection = standard ? null : field, FixedBench = shifted != null };
                }
                if (laneMatch == null) continue;
                bestRank = laneRank;
                best = laneMatch;
            }

            double Margin(GarrisonMap map, byte[][] observed, byte[][] expected, int first, int last)
            {
                double margin = double.MaxValue;
                foreach (var other in maps)
                {
                    if (other.Id == map.Id || Reference(other) is not { } rival) continue;
                    margin = Math.Min(margin, TerrainMargin(observed, expected, GateAndLanes(rival, first, last)));
                }
                return margin;
            }

            byte[][]? Reference(GarrisonMap map) =>
                _data.Fingerprints.TryGetValue(map.Id, out var refs) && refs.Count > 0
                    ? refs.GetValueOrDefault(camera) ?? refs.Values.First() : null;
        }
    }

    private static double TerrainMargin(byte[][] observed, byte[][] expected, byte[][] rival)
    {
        // Shared floor contributes no identity evidence. Apply the same colour correction and
        // distance cap to both references so covered points cannot vote for either variant.
        double difference = 0;
        int count = 0;
        for (int i = 0; i < observed.Length; i++)
        {
            if (ColorDistance(expected[i], rival[i]) < 25) continue;
            difference += Math.Min(DistanceCap, ColorDistance(observed[i], rival[i]))
                - Math.Min(DistanceCap, ColorDistance(observed[i], expected[i]));
            count++;
        }
        return count == 0 ? 0 : difference / count;
    }

    // Existing offline replay entry points use the same decision as the scanner.
    internal BoardMatch? RecognizeDesertPreparation(BmpPixels pixels) => Recognize(pixels);

    internal BoardMatch? RecognizePannedDesertOverlay(BmpPixels pixels) => Recognize(pixels);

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
    // A full board and bench can obscure nearly half the samples during calibration.
    private const double LockedCalibrationKeptShare = 0.5;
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
        // A confirmed bar and terrain are independent of whether the camera needs an override.
        bool confirmedBoss = match.HasBossBar && match.Side is not null &&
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

    internal bool ObserveView(BoardMatch? match)
    {
        if (match == null && (Current == null || ++_misses < 2)) return false;
        _misses = 0;
        if (Same(match, Current)) return false;
        Current = match;
        return true;
    }

    private static bool Same(BoardMatch? a, BoardMatch? b) =>
        a is not null && b is not null && a.Map.Id == b.Map.Id && a.Camera == b.Camera &&
        a.OverlayProjection == b.OverlayProjection && a.FieldProjection == b.FieldProjection && a.Side == b.Side;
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
