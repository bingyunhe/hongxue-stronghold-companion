using System.Drawing;

using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using FluentAssertions;

namespace HongxueCompanion.Tests.Services;

/// <summary>
/// 地图识别与格子数据：样例帧是休整期截图缩到 400×225 的 BMP（真实截图在 data/samples，未入库）。
/// </summary>
public class BoardRecognizerTests
{
    [Theory, Trait("Category", "LocalScreenshot")]
    [InlineData(1)]
    [InlineData(2)]
    public async Task PannedDesertOverlayUsesOwnShopAndRejectsEnemyAndTransition(int attempt)
    {
        if (Environment.GetEnvironmentVariable("ASPASSISTANT_DESERT_REPLAY") is not { } dir) return;
        var maps=await LoadAsync();
        var reader=new BoardRecognizer(maps);
        foreach (int step in Enumerable.Range(0,7))
        {
            var pixels=BmpPixels.TryRead(ImageBytes.ToBmp(File.ReadAllBytes(Path.Combine(dir,$"enemy-{attempt}-{step}.png"))))!;
            var match=reader.Recognize(pixels);
            if (step!=0) { Assert.Null(match); continue; }
            Assert.Equal("desert_crates",match!.Map.Id);
            var (x,y)=maps.Cameras[BoardCamera.Expanded].Project(2.5,.5);
            var aligned=match.OverlayProjection!.Project(2.5,.5);
            Assert.InRange((aligned.X-x)*pixels.Width,40,53);
            Assert.InRange(Math.Abs(aligned.Y-y)*pixels.Height,0,1);
        }
    }

    [Theory, Trait("Category", "LocalScreenshot")]
    [InlineData("mumu-shop-duplicates.png", "palace", "palace_arrows")]
    [InlineData("Board/palace-field-r3.png", "palace", "palace_arrows")]
    [InlineData("Board/palace_arrows_expanded.bmp", "palace_arrows", "palace")]
    [InlineData("shop-terminal-ui100-2000x1125.png", "desert_crates", "desert_cactus")]
    [InlineData("shop-ui100-2000x1125.png", "desert_crates", "desert_cactus")]
    [InlineData("shop-ursus-ui100-2000x1125.png", "desert_crates", "desert_cactus")]
    public async Task LockedMapRejectsSimilarLayouts(string file, string expected, string wrong)
    {
        var maps = await LoadAsync();
        var reader = new BoardRecognizer(maps);
        var pixels = BmpPixels.TryRead(ImageBytes.ToBmp(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", file))))!;
        Assert.Equal(expected, reader.Recognize(pixels)?.Map.Id);
        Assert.Equal(expected, reader.ForMap(maps.Find(expected)!).Recognize(pixels)?.Map.Id);
        var wrongView = reader.ForMap(maps.Find(wrong)!);
        Assert.Null(wrongView.Recognize(pixels));
        Assert.Null(wrongView.Recognize(pixels, out _, review: true));
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task SteelMapValidatesCurrentTerrainAndRejectsDragAndPanels()
    {
        var data = await LoadAsync();
        var reader = new BoardRecognizer(data);
        var path = Path.Combine(Environment.GetEnvironmentVariable("SHOP_MAT")!, "棋盘识别", "商店购买", "1797158588.png");
        var pixels = BmpPixels.TryRead(ImageBytes.ToBmp(File.ReadAllBytes(path)))!;
        var first = reader.Recognize(pixels)!;
        Assert.Equal("desert_steel", first.Map.Id);
        var view = reader.ForMap(first.Map);
        var current = view.Recognize(pixels)!;
        Assert.Equal(BoardCamera.Expanded, current.Camera);
        Assert.Equal(first.Score, current.Score);
        Assert.Null(view.Recognize(pixels, out _, review: true)?.OverlayProjection);
        Assert.Equal(0, current.Margin);
        using var drag = new Bitmap(path);
        using (var g = Graphics.FromImage(drag))
        {
            g.FillRectangle(Brushes.LimeGreen, 470, 130, 690, 490);
            g.FillRectangle(Brushes.Cyan, 470, 660, 760, 160);
        }
        var moving = BmpPixels.TryRead(ImageBytes.Encode(drag))!;
        Assert.True(LiveFieldReader.IsDragging(moving));
        Assert.Null(view.Recognize(moving));
        Assert.Null(view.Recognize(moving, out _, review: true));
        foreach (var file in new[] { "palace-round1-enemy-panel.png", "info-ingame-1920x1080.png",
            "regulation-level-shop-1449x815.png", "shop-terminal-ui100-2000x1125.png" })
            Assert.Null(view.Recognize(ImageBytes.ToBmp(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", file)))));

        var probe = new OcrScannerServiceTests.BoardSearchProbe(data);
        var full = probe.Reader();
        var locked = full.ForMap(first.Map);
        Assert.NotNull(full.Recognize(pixels));
        int before = probe.Searches;
        for (int i = 0; i < 6; i++) Assert.Null(locked.Recognize(moving));
        Assert.Equal(BoardCamera.Expanded, locked.Recognize(pixels)?.Camera);
        Assert.Equal(before, probe.Searches);

        var occupied = ImageBytes.ToBmp(File.ReadAllBytes(Path.Combine(FrameDir, "city-expanded-d5-occupied.png")));
        Assert.Equal(BoardCamera.Expanded, reader.ForMap(data.Find("city")!).Recognize(occupied)?.Camera);
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task ConfirmedViewRejectsIndistinguishableCameras()
    {
        var data = await LoadAsync();
        var map = data.Find("desert_camo")!;
        var pixels = BmpPixels.TryRead(Frame("desert_camo_expanded"))!;
        Assert.NotNull(new BoardRecognizer(data).ForMap(map).Recognize(pixels, out _));
        var ambiguous = new GarrisonBoardData
        {
            Maps = data.Maps, Bench = data.Bench,
            Cameras = data.Cameras.Keys.ToDictionary(c => c, _ => data.Cameras[BoardCamera.Expanded]),
            Fingerprints = new Dictionary<string, IReadOnlyDictionary<BoardCamera, byte[][]>>
            {
                [map.Id] = data.Cameras.Keys.ToDictionary(c => c, _ => data.Fingerprints[map.Id][BoardCamera.Expanded])
            }
        };
        Assert.Null(new BoardRecognizer(ambiguous).ForMap(map).Recognize(pixels, out _));
    }

    private static readonly string DataDir = Path.Combine(AppContext.BaseDirectory, "TestData", "Regulation");
    private static readonly string FrameDir = Path.Combine(AppContext.BaseDirectory, "TestData", "Board");

    private static async Task<GarrisonBoardData> LoadAsync() =>
        (await GarrisonBoardStore.LoadAsync(DataDir)) ?? throw new InvalidOperationException("缺少 garrison_maps.json");

    private static byte[] Frame(string name) => File.ReadAllBytes(Path.Combine(FrameDir, name + ".bmp"));

    [Theory]
    [InlineData(BoardCamera.Expanded, .105)]
    [InlineData(BoardCamera.Collapsed, .062)]
    public async Task MovingBossNeedsUniqueGateAndDistinctTerrain(BoardCamera camera, double pan)
    {
        var data = await LoadAsync();
        var reader = new BoardRecognizer(data);
        var floor = Pan(data.Cameras[camera], pan, 0, BoardSide.Right);
        using var frame = new Bitmap(1280, 720);
        DrawGate(frame, floor);
        Assert.Null(reader.Recognize(ImageBytes.Encode(frame)));
        DrawTerrain(frame, floor, data.Fingerprints["palace"][camera], (1, 1, 1), (0, 0, 0));
        Assert.NotEqual(BoardSide.Right, reader.Recognize(ImageBytes.Encode(frame))?.Side);
        DrawGate(frame, floor);
        var image = ImageBytes.Encode(frame);
        var match = reader.Recognize(image);
        Assert.Equal(BoardSide.Right, match?.Side);
        Assert.Equal("palace", match!.Map.Id);
        Assert.Equal(camera, match.Camera);
        Assert.Null(reader.ForMap(data.Find("palace_arrows")!).Recognize(image));
        Assert.Null(new BoardRecognizer(data) { MinMargin = 100 }.Recognize(image));
        DrawGate(frame, data.Cameras[camera]);
        Assert.NotEqual(BoardSide.Right, reader.Recognize(ImageBytes.Encode(frame))?.Side);
        DrawTerrain(frame, data.Cameras[camera], data.Fingerprints["palace"][camera], (1, 1, 1), (0, 0, 0));
        DrawGate(frame, data.Cameras[camera]);
        Assert.NotEqual(BoardSide.Right, reader.Recognize(ImageBytes.Encode(frame))?.Side);
    }

    [Fact]
    public async Task PreparationRequiresTerrainAndExactlyOneBlueGate()
    {
        var data = await LoadAsync();
        var reader = new BoardRecognizer(data);
        var locked = reader.ForMap(data.Find("desert_steel")!);
        var projection = Pan(data.Cameras[BoardCamera.Expanded], .023, .0165, BoardSide.Left);
        using var frame = new Bitmap(1280, 720);
        DrawTerrain(frame, projection, data.Fingerprints["desert_steel"][BoardCamera.Expanded], (.86, .82, .83), (0, 0, 0));
        void Reject()
        {
            var pixels = BmpPixels.TryRead(ImageBytes.Encode(frame))!;
            Assert.Null(reader.Recognize(pixels));
            Assert.Null(locked.Recognize(pixels, out _, review: true));
        }
        Reject();
        DrawGate(frame, projection);
        var pixels = BmpPixels.TryRead(ImageBytes.Encode(frame))!;
        Assert.Equal("desert_steel", reader.Recognize(pixels)?.Map.Id);
        Assert.Null(reader.ForMap(data.Find("city")!).Recognize(pixels));
        Assert.Equal(BoardCamera.Expanded, locked.Recognize(pixels)?.Camera);
        Assert.Null(new BoardRecognizer(data) { MinMargin = 100 }.Recognize(pixels));
        DrawGate(frame, Pan(data.Cameras[BoardCamera.Expanded], .023, .0165, BoardSide.Right));
        Reject();
        using (var g = Graphics.FromImage(frame)) g.Clear(Color.Black);
        DrawGate(frame, projection);
        Reject();
    }

    private static void DrawGate(Bitmap frame, BoardProjection view)
    {
        var (x, y) = view.Project(-.5, 3.5);
        float tile = (float)(Math.Abs(view.Project(.5, 3.5).X - x) * frame.Width);
        using var graphics = Graphics.FromImage(frame);
        using var pen = new Pen(Color.Cyan, 4);
        graphics.DrawRectangle(pen, (float)x * frame.Width - .4f * tile, (float)y * frame.Height - .8f * tile,
            .8f * tile, .85f * tile);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BossLastTwoColumnsCannotOverrideOrEraseTheBetterFullTerrain(bool locked)
    {
        var data = await LoadAsync();
        const BoardCamera camera = BoardCamera.Collapsed;
        var steel = data.Fingerprints["desert_steel"][camera];
        var cactus = data.Fingerprints["desert_cactus"][camera];
        // The two exposed columns favour cactus. The rest of the visible floor still
        // identifies steel, with slight shading so its local distance is not zero.
        var samples = steel.Select((rgb, i) =>
        {
            int col = i / 2 % 9 - 1;
            if (i / 18 == 4 || col >= 6) return new byte[3];
            if (col is -1 or 4 or 5) return cactus[i];
            return rgb.Select(v => (byte)Math.Clamp(v + (i % 2 == 0 ? 6 : -6), 0, 255)).ToArray();
        }).ToArray();
        using var frame = new Bitmap(1280, 720);
        DrawTerrain(frame, data.Cameras[camera], samples, (1, 1, 1), (0, 0, 0));
        DrawGate(frame, data.Cameras[camera]);
        using (var g = Graphics.FromImage(frame)) g.FillRectangle(Brushes.Red, 890, 252, 186, 7);
        var pixels = BmpPixels.TryRead(ImageBytes.Encode(frame))!;
        var reader = new BoardRecognizer(data);
        if (locked) reader = reader.ForMap(data.Find("desert_steel")!);
        var match = reader.Recognize(pixels, out _, review: locked);
        Assert.NotNull(match);
        Assert.Equal("desert_steel", match.Map.Id);
        Assert.Equal(camera, match.Camera);
        Assert.Equal(BoardSide.Left, match.Side);
        Assert.Null(reader.ForMap(data.Find("desert_cactus")!).Recognize(pixels));
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task BossRejectsCamoLockWhenSteelWinsOnTheOtherProjection()
    {
        if (Environment.GetEnvironmentVariable("ASPASSISTANT_BOSS_REPLAY") is not { } directory) return;
        var data = await LoadAsync();
        var image = File.ReadAllBytes(Path.Combine(directory, "桌面端商店展开.png"));
        var pixels = BmpPixels.TryRead(ImageBytes.ToBmp(image))!;
        var reader = new BoardRecognizer(data);
        Assert.Equal("desert_steel", reader.Recognize(pixels)?.Map.Id);
        Assert.Null(reader.ForMap(data.Find("desert_camo")!).Recognize(pixels, out _, review: true));
    }

    public static TheoryData<string, BoardCamera, bool> CrowdedViews
    {
        get
        {
            var cases = new TheoryData<string, BoardCamera, bool>();
            foreach (string map in new[] { "desert_crates", "desert_camo", "desert_cactus", "desert_laser", "desert_steel",
                "snow", "snow_ice", "palace", "palace_arrows", "city" })
            foreach (var camera in Enum.GetValues<BoardCamera>())
            foreach (bool bar in new[] { false, true })
                cases.Add(map, camera, bar);
            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(CrowdedViews))]
    public async Task CrowdedBossRejectsWrongLocksAndKeepsTheVisibleView(string id, BoardCamera camera, bool bar)
    {
        var data = await LoadAsync();
        var probe = new OcrScannerServiceTests.BoardSearchProbe(data);
        var reader = probe.Reader();
        var views = data.Maps.ToDictionary(map => map.Id, reader.ForMap);
        var refs = data.Fingerprints[id];
        var reference = refs.GetValueOrDefault(camera) ?? refs.Values.First();
        var crowded = reference.Select((rgb, i) =>
            i / 18 == 4 || i / 2 % 9 - 1 is (>= 0 and <= 2) or >= 6 ? new byte[3] : rgb).ToArray();
        foreach (var side in Enum.GetValues<BoardSide>())
        foreach (int width in new[] { 1280, 1600 })
        {
            using var frame = new Bitmap(width, width * 9 / 16);
            bool expanded = camera == BoardCamera.Expanded;
            var floor = Pan(data.Cameras[camera], expanded ? .023 : 0, expanded ? .0165 : 0, side);
            DrawTerrain(frame, floor, crowded, (1.18, 1.14, 1.10), (0, 0, 0));
            DrawGate(frame, floor);
            if (bar)
            {
                using var graphics = Graphics.FromImage(frame);
                graphics.FillRectangle(Brushes.Red, width * (side == BoardSide.Left ? .70f : .15f), width * .21f, width * .15f, 7);
            }
            var pixels = BmpPixels.TryRead(ImageBytes.Encode(frame))!;
            var match = reader.Recognize(pixels, out var detected);
            Assert.Equal(bar ? side : (BoardSide?)null, detected);
            Assert.NotNull(match);
            Assert.Equal(id, match.Map.Id);
            Assert.Equal(camera, match.Camera);
            Assert.Equal(side, match.Side);
            Assert.True(match.Margin >= reader.MinMargin);
            bool standard = !expanded && side == BoardSide.Left;
            Assert.Equal(standard, match.OverlayProjection == null);
            Assert.Equal(standard, match.FieldProjection == null);
            var overlay = match.OverlayProjection ?? data.Cameras[camera];
            var field = match.FieldProjection ?? data.Cameras[camera];
            Assert.Equal(floor.Project(4.5, 2.5).X, overlay.Project(4.5, 2.5).X, 8);
            var badges = expanded && !bar ? Pan(data.Cameras[camera], .023, 0, side) : floor;
            Assert.Equal(badges.Project(4.5, 2.5).X, field.Project(4.5, 2.5).X, 8);
            var stabilizer = new BoardMatchStabilizer();
            Assert.Equal(bar, stabilizer.Observe(match));
            if (!bar) Assert.True(stabilizer.Observe(reader.Recognize(pixels)));
            Assert.False(stabilizer.Observe(reader.Recognize(pixels)));
            Assert.Equal(camera, stabilizer.Current?.Camera);

            int searches = probe.Searches;
            foreach (var (map, view) in views)
            {
                var locked = view.Recognize(pixels, out _, review: true);
                if (map != id)
                {
                    Assert.True(locked == null, $"Accepted {map} for {id} ({side}, {width})");
                    continue;
                }
                Assert.NotNull(locked);
                Assert.Equal(id, locked.Map.Id);
                Assert.Equal(camera, locked.Camera);
                Assert.Equal(side, locked.Side);
                Assert.Equal(0, locked.Margin);
                Assert.Equal(standard, locked.OverlayProjection == null);
                Assert.Equal(standard, locked.FieldProjection == null);
                Assert.Equal(field.Project(2.5, 3.5), (locked.FieldProjection ?? data.Cameras[camera]).Project(2.5, 3.5));
                if (standard) Assert.False(stabilizer.ObserveView(locked));
            }
            Assert.Equal(searches, probe.Searches);
        }
    }

    [Fact]
    public async Task OnlyLockedCalibrationAcceptsHalfCoveredExpandedBoard()
    {
        var data = await LoadAsync();
        const string id = "desert_steel";
        const BoardCamera camera = BoardCamera.Expanded;
        var reference = data.Fingerprints[id][camera];
        // Cover 44 of 90 samples, spreading bright and dark obstructions across the board.
        // Keep a small colour variation on the exposed floor after exposure correction.
        var crowded = reference.Select((rgb, index) =>
        {
            int rank = index * 37 % reference.Length;
            if (rank < 44) return rank % 2 == 0 ? new byte[] { 255, 255, 255 } : new byte[3];
            int shift = rank % 2 == 0 ? 5 : -5;
            return rgb.Select(value => (byte)Math.Clamp(value + shift, 0, 255)).ToArray();
        }).ToArray();
        using var frame = new Bitmap(1280, 720);
        DrawTerrain(frame, data.Cameras[camera], crowded, (.86, .82, .83), (0, 0, 0));
        var pixels = BmpPixels.TryRead(ImageBytes.Encode(frame))!;
        var reader = new BoardRecognizer(data);
        var locked = reader.ForMap(data.Find(id)!);
        Assert.Null(reader.Recognize(pixels));
        Assert.Null(locked.Recognize(pixels, out _, review: true));
        var match = locked.Recognize(pixels);
        Assert.NotNull(match);
        Assert.Equal(id, match.Map.Id);
        Assert.Equal(camera, match.Camera);
        Assert.InRange(match.Score, 0, 11);
        foreach (var wrong in data.Maps.Where(map => map.Id != id))
            Assert.Null(reader.ForMap(wrong).Recognize(pixels));
    }

    [Theory, Trait("Category", "LocalScreenshot")]
    [InlineData("palace-round1-enemy-panel.png")]
    [InlineData("palace-round8-enemy-panel.png")]
    [InlineData("info-ingame-1920x1080.png")]
    public async Task CalibrationRejectsPanelsDuringDiscoveryAndAfterLock(string file)
    {
        var data = await LoadAsync();
        var reader = new BoardRecognizer(data);
        var frame = ImageBytes.ToBmp(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", file)));
        Assert.Null(reader.Recognize(frame));
        foreach (var map in data.Maps)
        {
            var locked = reader.ForMap(map);
            Assert.Null(locked.Recognize(frame));
            Assert.Null(locked.Recognize(BmpPixels.TryRead(frame)!, out _, review: true));
        }
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task OrdinaryGateAtEdgeOfSearchBoxDoesNotConfirmBossPan()
    {
        var data = await LoadAsync();
        var reader = new BoardRecognizer(data);
        var path = Path.Combine(AppContext.BaseDirectory, "TestData", "ui90-1600", "商店普通.png");
        var pixels = BmpPixels.TryRead(ImageBytes.ToBmp(File.ReadAllBytes(path)))!;
        Assert.Null(reader.Recognize(pixels)?.OverlayProjection);
        foreach (var map in data.Maps)
            Assert.Null(reader.ForMap(map).Recognize(pixels, out _, review: true)?.OverlayProjection);
    }

    [Theory]
    [InlineData("desert_laser", BoardCamera.Collapsed, .75, .77, .76, 5.5, 4.7, 12.1)]
    [InlineData("palace_arrows", BoardCamera.Expanded, 1.27, 1.20, 1.18, 2, 1, 0)]
    public async Task Recognize_CompensatesForExposureAndColorCast(string id, BoardCamera camera,
        double red, double green, double blue, double redOffset, double greenOffset, double blueOffset)
    {
        var data = await LoadAsync();
        using var frame = new Bitmap(1280, 720);
        DrawTerrain(frame, data.Cameras[camera], data.Fingerprints[id][camera],
            (red, green, blue), (redOffset, greenOffset, blueOffset));
        var reader = new BoardRecognizer(data);
        var image = ImageBytes.Encode(frame);
        var match = reader.Recognize(image);
        Assert.NotNull(match);
        Assert.Equal(id, match.Map.Id);
        Assert.Equal(camera, match.Camera);
        Assert.Equal(camera, reader.ForMap(match.Map).Recognize(image)?.Camera);
    }

    [Theory]
    [InlineData("snow", BoardSide.Left)]
    [InlineData("desert_camo", BoardSide.Right)]
    public async Task BossCamera_CompensatesForExposureAndColorCast(string id, BoardSide side)
    {
        var data = await LoadAsync();
        const BoardCamera camera = BoardCamera.Expanded;
        using var frame = new Bitmap(1280, 720);
        var projection = Pan(data.Cameras[camera], .029, 0, side);
        DrawTerrain(frame, projection, data.Fingerprints[id][camera], (.73, .76, .77), (4, 4, 8));
        using var graphics = Graphics.FromImage(frame);
        using var healthBar = new SolidBrush(Color.FromArgb(190, 4, 8));
        graphics.FillRectangle(healthBar, side == BoardSide.Left ? 890 : 191, id == "snow" ? 338 : 252, 186, 7);
        var match = new BoardRecognizer(data).Recognize(ImageBytes.Encode(frame));
        Assert.NotNull(match);
        Assert.Equal(id, match.Map.Id);
        Assert.Equal(side, match.Side);
        Assert.Equal(camera, match.Camera);
        Assert.NotNull(match.FieldProjection);
    }

    [Fact]
    public async Task PannedDesertOverlay_CompensatesForExposureAndColorCast()
    {
        var data = await LoadAsync();
        const BoardCamera camera = BoardCamera.Expanded;
        using var frame = new Bitmap(1280, 720);
        var projection = Pan(data.Cameras[camera], .023, .0165, BoardSide.Left);
        DrawTerrain(frame, projection, data.Fingerprints["desert_crates"][camera], (.72, .74, .76), (3, 4, 7));
        var reader = new BoardRecognizer(data);
        Assert.Null(reader.Recognize(ImageBytes.Encode(frame)));
        DrawGate(frame, projection);
        var pixels = BmpPixels.TryRead(ImageBytes.Encode(frame))!;
        var match = reader.Recognize(pixels);
        Assert.NotNull(match);
        Assert.Equal("desert_crates", match.Map.Id);
        var probe = new OcrScannerServiceTests.BoardSearchProbe(data);
        var locked = probe.Reader().ForMap(match.Map);
        var searches = probe.Searches;
        var overlay = locked.Recognize(pixels)!;
        Assert.NotNull(overlay.OverlayProjection);
        Assert.NotNull(overlay.FieldProjection);
        Assert.Equal(searches, probe.Searches);
        Assert.Equal(camera, match.Camera);
        Assert.Equal(projection.Project(4.5, 2.5), match.OverlayProjection!.Project(4.5, 2.5));
    }

    [Theory]
    [InlineData(.49, .49, .49)]
    [InlineData(1.43, 1.43, 1.43)]
    [InlineData(.67, .87, 1.08)]
    public async Task Recognize_RejectsTerrainOutsideCompensationLimits(double red, double green, double blue)
    {
        var data = await LoadAsync();
        const BoardCamera camera = BoardCamera.Collapsed;
        using var frame = new Bitmap(1280, 720);
        DrawTerrain(frame, data.Cameras[camera], data.Fingerprints["desert_laser"][camera], (red, green, blue), (0, 0, 0));
        Assert.Null(new BoardRecognizer(data).Recognize(ImageBytes.Encode(frame)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Recognize_RejectsSolidAndGradientFrames(bool gradient)
    {
        var data = await LoadAsync();
        using var frame = new Bitmap(1280, 720);
        using var graphics = Graphics.FromImage(frame);
        var start = Color.FromArgb(111, 92, 74);
        var end = gradient ? Color.FromArgb(149, 124, 100) : start;
        using var brush = new System.Drawing.Drawing2D.LinearGradientBrush(
            new Rectangle(0, 0, frame.Width, frame.Height), start, end, 0f);
        graphics.FillRectangle(brush, 0, 0, frame.Width, frame.Height);
        var pixels = BmpPixels.TryRead(ImageBytes.Encode(frame))!;
        var recognizer = new BoardRecognizer(data);
        Assert.Null(recognizer.Recognize(pixels));
        foreach (var map in data.Maps) Assert.Null(recognizer.ForMap(map).Recognize(pixels));
    }

    [Theory]
    [InlineData("ban-sample-1920x1080.png")]
    [InlineData("info-ingame-1920x1080.png")]
    [InlineData("gameplay-markers-1920x1080.png")]
    [InlineData("single_player1.png")]
    [InlineData("user-ban-3-xianjing-1936x1119.png")]
    public async Task Recognize_RejectsNonBoardScreens(string file)
    {
        var data = await LoadAsync();
        var frame = ImageBytes.ToBmp(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", file)));
        Assert.Null(new BoardRecognizer(data).Recognize(frame));
    }

    internal static BoardProjection Pan(BoardProjection projection, double offset, double skew, BoardSide side) =>
        new(new[] { (0d, 0d), (6d, 0d), (0d, 4d), (6d, 4d) }.Select(grid =>
        {
            var (x, y) = projection.Project(grid.Item1, grid.Item2);
            x += offset + skew * y;
            return (grid, (side == BoardSide.Left ? x : 1 - x, y));
        }).ToArray());

    internal static void DrawTerrain(Bitmap frame, BoardProjection projection, byte[][] reference,
        (double R, double G, double B) scales, (double R, double G, double B) offsets)
    {
        using var graphics = Graphics.FromImage(frame);
        graphics.Clear(Color.FromArgb(2, 3, 5));
        int index = 0;
        for (int row = 0; row < 5; row++)
        for (int col = -1; col <= 7; col++)
        foreach (var (dx, dy) in new[] { (.32, .72), (.72, .32) })
        {
            var (x, y) = projection.Project(col + dx, row + dy);
            int radius = Math.Max(2, (int)(Math.Abs(projection.Project(col + dx + .1, row + dy).X - x) * frame.Width));
            var rgb = reference[index++];
            using var brush = new SolidBrush(Color.FromArgb(
                Scale(rgb[0], scales.R, offsets.R), Scale(rgb[1], scales.G, offsets.G), Scale(rgb[2], scales.B, offsets.B)));
            graphics.FillRectangle(brush, (int)(x * frame.Width) - radius, (int)(y * frame.Height) - radius,
                radius * 2 + 1, radius * 2 + 1);
        }

        static int Scale(byte value, double scale, double offset) => (int)Math.Clamp(Math.Round(value * scale + offset), 0, 255);
    }

    [Theory]
    [InlineData("snow", BoardSide.Left)]
    [InlineData("desert_camo", BoardSide.Left)]
    [InlineData("desert_camo", BoardSide.Right)]
    [InlineData("snow_ice", BoardSide.Left)]
    [InlineData("snow_ice", BoardSide.Right)]
    [InlineData("palace", BoardSide.Left)]
    [InlineData("palace", BoardSide.Right)]
    [InlineData("palace_arrows", BoardSide.Left)]
    [InlineData("palace_arrows", BoardSide.Right)]
    [InlineData("city", BoardSide.Left)]
    [InlineData("city", BoardSide.Right)]
    public async Task BossCameraRequiresBothVisibleTerrainAndTheHealthBar(string id, BoardSide side)
    {
        var data = await LoadAsync();
        var reader = new BoardRecognizer(data);
        using var frame = new Bitmap(1280, 720);
        using var graphics = Graphics.FromImage(frame);
        var projection = data.Cameras[BoardCamera.Expanded];
        var actual = new BoardProjection(new[] { (0d, 0d), (6d, 0d), (0d, 4d), (6d, 4d) }.Select(grid =>
        {
            var (x, y) = projection.Project(grid.Item1, grid.Item2);
            x += .029;
            return (grid, (side == BoardSide.Left ? x : 1 - x, y));
        }).ToArray());
        graphics.Clear(Color.FromArgb(2, 3, 5));
        int index = 0;
        var reference = data.Fingerprints[id][BoardCamera.Expanded];
        for (int row = 0; row < 5; row++)
        for (int col = -1; col <= 7; col++)
        foreach (var (dx, dy) in new[] { (.32, .72), (.72, .32) })
        {
            var (x, y) = actual.Project(col + dx, row + dy);
            int radius = Math.Max(2, (int)(Math.Abs(actual.Project(col + dx + .1, row + dy).X - x) * frame.Width));
            var rgb = reference[index++];
            using var brush = new SolidBrush(Color.FromArgb(rgb[0], rgb[1], rgb[2]));
            graphics.FillRectangle(brush, (int)(x * frame.Width) - radius, (int)(y * frame.Height) - radius,
                radius * 2 + 1, radius * 2 + 1);
        }
        int left = side == BoardSide.Left ? 882 : 183;
        graphics.FillRectangle(Brushes.SaddleBrown, left, 130, 215, 210);
        Assert.Null(reader.Recognize(ImageBytes.Encode(frame)));

        graphics.FillRectangle(Brushes.Red, left + 8, id == "snow" ? 338 : 252, 186, 7);
        var match = reader.Recognize(ImageBytes.Encode(frame));
        Assert.NotNull(match);
        Assert.Equal(id, match.Map.Id);
        Assert.Equal(side, match.Side);
        Assert.Equal(BoardCamera.Expanded, match.Camera);
        Assert.Same(match.OverlayProjection, match.FieldProjection);
        var stabilizer = new BoardMatchStabilizer();
        Assert.True(stabilizer.Observe(match));
        Assert.Same(match, stabilizer.Current);
        Assert.Equal(actual.Project(4.5, 2.5).X, match.FieldProjection!.Project(4.5, 2.5).X, 8);
        var probe = new OcrScannerServiceTests.BoardSearchProbe(data);
        var search = probe.Reader();
        Assert.NotNull(search.Recognize(ImageBytes.Encode(frame)));
        int before = probe.Searches;
        Assert.True(before > 0);
        var locked = search.ForMap(match.Map);
        var view = locked.Recognize(ImageBytes.Encode(frame))!;
        Assert.Equal(side, view.Side);
        Assert.Equal(0, view.Margin);
        Assert.Equal(match.FieldProjection.Project(4.5, 2.5), view.FieldProjection!.Project(4.5, 2.5));
        var manual = locked.Recognize(BmpPixels.TryRead(ImageBytes.Encode(frame))!, out var detected, review: true);
        Assert.Equal(side, detected);
        Assert.Equal(view, manual);
        Assert.Equal(before, probe.Searches);

        graphics.Clear(Color.FromArgb(2, 3, 5));
        graphics.FillRectangle(Brushes.Red, left + 8, id == "snow" ? 338 : 252, 186, 7);
        Assert.Null(reader.Recognize(ImageBytes.Encode(frame)));
        Assert.Null(locked.Recognize(ImageBytes.Encode(frame)));
        Assert.Equal(before, probe.Searches);
    }

    [Theory]
    [InlineData(BoardSide.Left)]
    [InlineData(BoardSide.Right)]
    public async Task BossCameraRejectsIndistinguishablePalaceVariants(BoardSide side)
    {
        var data = await LoadAsync();
        const BoardCamera camera = BoardCamera.Expanded;
        var palace = data.Fingerprints["palace"][camera];
        var arrows = data.Fingerprints["palace_arrows"][camera];
        var ambiguous = palace.Zip(arrows, (first, second) =>
            first.Zip(second, (a, b) => (byte)((a + b) / 2)).ToArray()).ToArray();
        using var frame = new Bitmap(1280, 720);
        DrawTerrain(frame, Pan(data.Cameras[camera], .029, 0, side), ambiguous, (1, 1, 1), (0, 0, 0));
        using var graphics = Graphics.FromImage(frame);
        graphics.FillRectangle(Brushes.Red, side == BoardSide.Left ? 890 : 191, 252, 186, 7);
        Assert.Null(new BoardRecognizer(data).Recognize(ImageBytes.Encode(frame)));
    }

    [Fact]
    public void TypewriterPatchRequiresTheCarriageAndKeys()
    {
        using var frame = new Bitmap(140, 140);
        using var graphics = Graphics.FromImage(frame);
        int[] colors =
        [
            0xbac0cb, 0x9b999e, 0xc7c6c9, 0xd7d8da, 0x9f998f,
            0xbfb9af, 0x727173, 0x636165, 0x5c5a5c, 0x6a696c,
            0x5c6c7e, 0x574e43, 0x736e70, 0x665c50, 0x9fa3b0,
            0x45474a, 0x746f67, 0xaeaaa8, 0x8a898b, 0x474a55,
        ];
        int[] columns = [-10, -2, 7, 15, 23];
        var foot = new Point(64, 64);
        for (int row = 0; row < 4; row++)
        for (int col = 0; col < columns.Length; col++)
        {
            using var brush = new SolidBrush(Color.FromArgb(unchecked((int)0xff000000) | colors[row * 5 + col]));
            graphics.FillRectangle(brush, foot.X + columns[col] - 1, foot.Y - 2 + row * 6, 3, 3);
        }

        Assert.True(LiveFieldReader.IsTypewriter(BmpPixels.TryRead(ImageBytes.Encode(frame))!, foot, 70));
        graphics.FillRectangle(Brushes.DarkSlateGray, 54, 68, 34, 16);
        Assert.False(LiveFieldReader.IsTypewriter(BmpPixels.TryRead(ImageBytes.Encode(frame))!, foot, 70));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MobileShieldNeedsBothTheShellAndChevron(bool bench)
    {
        using var frame = new Bitmap(180, 180);
        using var graphics = Graphics.FromImage(frame);
        var foot = new Point(90, 100);
        int x = foot.X + (bench ? -12 : -7), y = foot.Y + (bench ? -63 : -47);
        // Paint a synthetic shell and emblem on a tile-relative sample grid.
        int[] palette = [0x242625, 0x434540, 0x625f54, 0x89837e, 0xc59496, 0x91464e];
        string[] decal = ["102100", "111000", "100022", "000330", "401350", "201450"];
        for (int row = 0; row < decal.Length; row++)
        for (int col = 0; col < decal[row].Length; col++)
        {
            int color = palette[decal[row][col] - '0'];
            using var brush = new SolidBrush(Color.FromArgb(color >> 16, color >> 8 & 255, color & 255));
            graphics.FillRectangle(brush, x + col * 5 - 1, y + row * 6 - 1, 3, 3);
        }
        Assert.True(LiveFieldReader.IsMobileShield(BmpPixels.TryRead(ImageBytes.Encode(frame))!, foot, 100, bench));
        graphics.Clear(Color.FromArgb(47, 48, 47));
        Assert.False(LiveFieldReader.IsMobileShield(BmpPixels.TryRead(ImageBytes.Encode(frame))!, foot, 100, bench));
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task CollapsedBenchReadsDarkTierFourBadgeAndKeepsEmptySeats()
    {
        var maps = await LoadAsync();
        using var reader = new LiveFieldReader(Path.Combine(AppContext.BaseDirectory, "data"), maps);
        var image = File.ReadAllBytes(Path.Combine(FrameDir, "redfloor-memory-r9.png"));
        var frame = BmpPixels.TryRead(ImageBytes.ToBmp(image))!;
        var board = new BoardRecognizer(maps).Recognize(frame)!;
        Assert.Equal(BoardCamera.Collapsed, board.Camera);
        var marks = reader.Read(frame, board, identify: false);
        Assert.Equal(4, Assert.Single(marks, mark => mark.Slot == new FieldSlot(7, -1)).Tier);
        Assert.DoesNotContain(marks, mark => mark.Slot.Bench && mark.Slot.Col < 4);
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task CollapsedBossBadgeSearchRejectsEmptyBenchAndShopEdge()
    {
        var maps = await LoadAsync();
        using var reader = new LiveFieldReader(Path.Combine(AppContext.BaseDirectory, "data"), maps);
        var image = File.ReadAllBytes(Path.Combine(FrameDir, "palace-field-r4.png"));
        var frame = BmpPixels.TryRead(ImageBytes.ToBmp(image))!;
        var board = new BoardRecognizer(maps).Recognize(frame)!;
        Assert.Equal(BoardCamera.Collapsed, board.Camera);
        var marks = reader.Read(frame, board with { Side = BoardSide.Left }, identify: true);
        Assert.DoesNotContain(marks, mark => mark.Slot.Bench);
    }

    [Theory, Trait("Category", "LocalScreenshot")]
    [InlineData("桌面端", false)]
    [InlineData("模拟器", true)]
    public async Task CollapsedBossBenchRecoversScaledBadgesAndKeepsEmptySeat(string device, bool android)
    {
        if (Environment.GetEnvironmentVariable("ASPASSISTANT_BOSS_REPLAY") is not { } directory) return;
        var maps = await LoadAsync();
        using var reader = new LiveFieldReader(Path.Combine(AppContext.BaseDirectory, "data"), maps);
        var image = File.ReadAllBytes(Path.Combine(directory, device + "商店收起.png"));
        var frame = BmpPixels.TryRead(ImageBytes.ToBmp(image))!;
        var board = new BoardRecognizer(maps).Recognize(frame)!;
        Assert.Equal(BoardCamera.Collapsed, board.Camera);
        Assert.Null(board.FieldProjection);

        foreach (var (identify, force) in new[] { (false, false), (true, true), (true, false) })
        {
            var marks = reader.Read(frame, board, identify, force, android: android);
            var bench = marks.Where(m => m.Slot.Bench).OrderBy(m => m.Slot.Col).ToArray();
            Assert.Equal(8, marks.Count(m => !m.Slot.Bench));
            Assert.Equal(Enumerable.Range(1, 9), bench.Select(m => m.Slot.Col));
            Assert.Equal(new[] { 1, 3, 2, 6, 5, 3, 6, 4, 2 }, bench.Select(m => m.Tier));
        }
    }

    [Fact]
    public async Task AlternatingBadgeScansPreserveBoundsOrderAndTierAcrossCells()
    {
        string data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = (await GarrisonBoardStore.LoadAsync(data))!;
        using var reader = new LiveFieldReader(data, maps);
        var map = new GarrisonMap("badge-test", "badge-test", 2, new[,]
        {
            { BoardCellType.Ground, BoardCellType.Blocked, BoardCellType.Blocked },
            { BoardCellType.Blocked, BoardCellType.Ground, BoardCellType.Blocked },
            { BoardCellType.Blocked, BoardCellType.Blocked, BoardCellType.High }
        }, []);
        var expanded = DrawFrame(true);
        var collapsed = DrawFrame(false);
        for (int pass = 0; pass < 2; pass++)
        {
            Check(expanded, BoardCamera.Expanded, BoardSide.Left);
            Check(collapsed, BoardCamera.Collapsed, null);
            Check(collapsed, BoardCamera.Collapsed, BoardSide.Left);
        }

        void Check(BmpPixels pixels, BoardCamera camera, BoardSide? side)
        {
            var board = new BoardMatch(map, camera, 1, 1) { Side = side };
            var trace = new Dictionary<FieldSlot, SlotReading>();
            var marks = reader.ReadWithTrace(pixels, board, false, true, default, trace);
            bool open = camera == BoardCamera.Expanded;
            bool extra = !open && side != null;
            var expected = new List<(FieldSlot Slot, int Tier, Point Foot)>();
            void Cell(FieldSlot slot, Rectangle bounds, int tier, int x, int y)
            {
                Assert.Equal((bounds, tier), (trace[slot].Bounds, trace[slot].BadgeTier));
                if (tier != 0) expected.Add((slot, tier, new Point(x, y)));
            }

            Assert.Equal(13, trace.Count);
            Cell(new(2, 0), open ? new(833, 111, 71, 89) : new(882, 179, 71, 89), 1, open ? 903 : 952, open ? 280 : 348);
            Cell(new(3, 1), open ? new(934, 190, 71, 89) : new(1002, 277, 71, 89), 2, open ? 1004 : 1072, open ? 359 : 446);
            Cell(new(4, 2), open ? new(1042, 263, 71, 101) : new(1130, 370, 71, 101), 3, open ? 1112 : 1200, open ? 402 : 509);
            for (int col = 0; col < 10; col++)
            {
                int x = (int)Math.Round(open ? 254 + col * 121.2 : 170 + col * 149.5);
                int tier = col switch { 0 => 2, 4 => 1, 1 when extra => 1, 3 when extra => 3, _ => 0 };
                // A miss at 42 extends the search through 45, growing the union by one pixel.
                int size = extra && col is not (0 or 1 or 4) ? 69 : 68;
                Cell(new(col, -1), open ? new(x - 40, 555, 80, 88) : new(x - 34, 764, size, size),
                    tier, x + 35, open ? 741 : 930);
            }
            Assert.Equal(expected, marks.Select(m => (m.Slot, m.Tier, m.Foot)));
        }

        BmpPixels DrawFrame(bool open)
        {
            using var frame = new Bitmap(1920, 1080);
            using var g = Graphics.FromImage(frame);
            g.Clear(Color.Black);
            Badge(open ? 868 : 917, open ? 168 : 236, 1, 40);
            if (open) g.FillRectangle(Brushes.DarkGray, 848, 148, 40, 19);
            Badge(open ? 969 : 1037, open ? 247 : 334, 2, 34);
            Badge(open ? 1077 : 1165, open ? 290 : 397, 3, 44); // Raised by 42 pixels.
            Badge(open ? 254 : 170, open ? 609 : 798, 2, 40);
            Badge(open ? 739 : 768, open ? 609 : 798, 1, 34);
            if (!open)
            {
                Badge(320, 798, 1, 42);
                Badge(618, 798, 3, 45);
            }
            return BmpPixels.TryRead(ImageBytes.Encode(frame))!;

            void Badge(int x, int y, int tier, int size)
            {
                using var badge = new Bitmap(Path.Combine(data, "template", $"field-tier-{tier}.png"));
                int left = x - size / 2, top = y - size / 2;
                if (size is 42 or 45)
                {
                    // Paint only the requested scale's sample points so 34, 40 and 44 cannot match first.
                    using var template = new Bitmap(44, 44);
                    using (var canvas = Graphics.FromImage(template))
                    {
                        canvas.Clear(Color.Black);
                        canvas.DrawImage(badge, new Rectangle(0, 0, 44, 44), new Rectangle(Point.Empty, badge.Size), GraphicsUnit.Pixel);
                    }
                    using var sparse = new Bitmap(size, size);
                    foreach (int n in new[] { 10, 20 })
                    for (int j = 0; j < n; j++)
                    for (int i = 0; i < n; i++)
                        sparse.SetPixel((int)((i + .5) * size / n), (int)((j + .5) * size / n),
                            template.GetPixel((int)((i + .5) * 44 / n), (int)((j + .5) * 44 / n)));
                    foreach (int row in new[] { size / 3, size / 2, size * 2 / 3 }) sparse.SetPixel(2, row, Color.White);
                    g.DrawImageUnscaled(sparse, left, top);
                }
                else
                    g.DrawImage(badge, new Rectangle(left, top, size, size), new Rectangle(Point.Empty, badge.Size), GraphicsUnit.Pixel);
                for (int dx = 18; dx < 65; dx += 4) g.FillRectangle(Brushes.White, x + dx, y + 55, 2, 20);
            }
        }
    }

    [Theory]
    [InlineData(BoardCamera.Expanded)]
    [InlineData(BoardCamera.Collapsed)]
    public async Task HighGroundReadsElevatedBadgeWithoutTakingBadgeFromPreviousRow(BoardCamera camera)
    {
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = (await GarrisonBoardStore.LoadAsync(data))!;
        var reader = new LiveFieldReader(data, maps);
        using var frame = new Bitmap(1920, 1080);
        using var badge = new Bitmap(Path.Combine(data, "template", "field-tier-1.png"));
        var projection = maps.Cameras[camera];
        bool expanded = camera == BoardCamera.Expanded;
        var readings = new Dictionary<FieldSlot, SlotReading>();

        DrawBadge(row: 1, elevation: 0);
        Read(BoardCellType.High);
        Assert.Equal(1, readings[new(3, 1)].BadgeTier);
        Assert.Equal(0, readings[new(3, 2)].BadgeTier);

        DrawBadge(row: 2, elevation: 42);
        Read(BoardCellType.Ground);
        Assert.Equal(0, readings[new(3, 2)].BadgeTier);
        Read(BoardCellType.High);
        Assert.Equal(1, readings[new(3, 2)].BadgeTier);

        void DrawBadge(int row, int elevation)
        {
            var (x, y) = projection.Project(3.5, row + .5);
            double tile = (projection.Project(4.5, row + .5).X - x) * frame.Width;
            int left = (int)Math.Round(x * frame.Width - tile * (expanded ? .4 : .35)) - 20;
            int top = (int)Math.Round(y * frame.Height) - (expanded ? 110 : 116 - 2 * row) - elevation - 20;
            using var graphics = Graphics.FromImage(frame);
            graphics.DrawImage(badge, new Rectangle(left, top, 40, 40));
        }

        void Read(BoardCellType type)
        {
            var map = new GarrisonMap("badge-test", "badge-test", 3,
                new[,] { { BoardCellType.Blocked }, { BoardCellType.Ground }, { type } }, []);
            var pixels = BmpPixels.TryRead(ImageBytes.Encode(frame))!;
            reader.ReadWithTrace(pixels, new(map, camera, 1, 1), false, true, CancellationToken.None, readings);
        }
    }

    [Trait("Category", "LocalScreenshot")]
    [Theory]
    [InlineData("city-round9-four-marks.png", "奥尔佳")]
    [InlineData("city-expanded-d5-occupied.png", "折桠")]
    public async Task CityReviewRanksA7WithoutAPurchaseShortlist(string image, string expected)
    {
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = (await GarrisonBoardStore.LoadAsync(data))!;
        var reader = new LiveFieldReader(data, maps);
        var pixels = BmpPixels.TryRead(ImageBytes.ToBmp(File.ReadAllBytes(Path.Combine(FrameDir, image))))!;
        var match = new BoardRecognizer(maps).Recognize(pixels)!;
        var ranked = reader.RankReviewCandidates(pixels, match, new(4, 0));
        Assert.Equal(3, ranked.Distinct().Count());
        Assert.Equal(expected, ranked[0]);
        Assert.Empty(reader.RankReviewCandidates(pixels, match, new(4, -1)));
    }

    [Trait("Category", "LocalScreenshot")]
    [Fact]
    public async Task CityExpandedReadsBodyWithoutBadgeAndReleasesEmptyCells()
    {
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = (await GarrisonBoardStore.LoadAsync(data))!;
        var reader = new LiveFieldReader(data, maps);
        var board = new BoardRecognizer(maps);
        using var occupied = new System.Drawing.Bitmap(Path.Combine(FrameDir, "manual-roster-round6.png"));
        using var scaled = new System.Drawing.Bitmap(occupied, 1280, 720);
        foreach (var frame in new[] { occupied, scaled })
        {
            var marks = Read(frame);
            Assert.Equal("陨星", marks[new(1, 2)].StandaloneName);
            Assert.Equal("地灵", marks[new(2, 1)].StandaloneName);
            Assert.DoesNotContain(new FieldSlot(1, 1), marks.Keys);
            Assert.DoesNotContain(new FieldSlot(3, 1), marks.Keys);
        }
        using var empty = new System.Drawing.Bitmap(Path.Combine(FrameDir, "city-expanded-empty-c4-b5.png"));
        using var marked = new System.Drawing.Bitmap(Path.Combine(FrameDir, "city-expanded-a6-174304.png"));
        var topRow = Read(marked);
        Assert.Equal(6, topRow.Keys.Count(slot => !slot.Bench));
        foreach (var (slot, name) in new (FieldSlot, string)[] {
            (new(3,0),"烈夏"), (new(2,1),"地灵"), (new(4,1),"奥尔佳"),
            (new(1,2),"陨星"), (new(2,2),"卡达"), (new(4,2),"“暴躁铁皮”") })
            Assert.Equal(name, topRow[slot].StandaloneName);
        Assert.Equal("灰喉", topRow[new(5, -1)].StandaloneName);
        Assert.DoesNotContain(new FieldSlot(2, 0), topRow.Keys);
        Assert.DoesNotContain(new FieldSlot(4, 0), topRow.Keys);
        var cleared = Read(empty);
        Assert.DoesNotContain(new FieldSlot(1, 2), cleared.Keys);
        Assert.DoesNotContain(new FieldSlot(2, 1), cleared.Keys);
        using var doubleLeto = new System.Drawing.Bitmap(Path.Combine(FrameDir, "manual-roster-round5.png"));
        var fifth = Read(doubleLeto);
        Assert.Equal("烈夏", fifth[new(3, 0)].StandaloneName);
        Assert.Equal("烈夏", fifth[new(3, 1)].StandaloneName);
        using var roundNine = new System.Drawing.Bitmap(Path.Combine(FrameDir, "city-round9-four-marks.png"));
        var ninth = Read(roundNine);
        Assert.Equal(new[] { "A6","A7","B6","B7","C5","C7","D4","D5" },
            ninth.Keys.Where(s => !s.Bench).Select(s => s.ToString()).Order().ToArray());
        Assert.Equal("地灵",ninth[new(2,3)].StandaloneName);
        Assert.Equal("烈夏",ninth[new(1,3)].StandaloneName);
        Assert.Equal("“暴躁铁皮”",ninth[new(4,2)].StandaloneName);
        using var beforeMove = new System.Drawing.Bitmap(Path.Combine(FrameDir, "city-expanded-d5-occupied.png"));
        using var afterMove = new System.Drawing.Bitmap(Path.Combine(FrameDir, "city-expanded-d5-cleared.png"));
        var before = Read(beforeMove);
        var after = Read(afterMove);
        Assert.Contains(new FieldSlot(2, 3), before.Keys);
        Assert.DoesNotContain(new FieldSlot(2, 3), after.Keys);
        Assert.Equal("灰喉", before[new(3, 0)].StandaloneName);
        Assert.Equal("折桠", after[new(3, 0)].StandaloneName);

        Dictionary<FieldSlot,FieldMark> Read(System.Drawing.Bitmap frame)
        {
            var pixels = BmpPixels.TryRead(ImageBytes.ToBmp(ImageBytes.Encode(frame)))!;
            var match = board.Recognize(pixels)!;
            Assert.Equal("city", match.Map.Id);
            Assert.Equal(BoardCamera.Expanded, match.Camera);
            return reader.Read(pixels, match, true, true).ToDictionary(mark => mark.Slot);
        }
    }

    [Trait("Category", "LocalScreenshot")]
    [Theory]
    [InlineData("snow_collapsed", "snow", BoardCamera.Collapsed)]
    [InlineData("desert_camo_expanded", "desert_camo", BoardCamera.Expanded)]
    [InlineData("palace_arrows_expanded", "palace_arrows", BoardCamera.Expanded)]
    public async Task Recognize_FindsMapAndCamera(string frame, string mapId, BoardCamera camera)
    {
        var recognizer = new BoardRecognizer(await LoadAsync());
        var match = recognizer.Recognize(Frame(frame));
        match.Should().NotBeNull();
        match!.Map.Id.Should().Be(mapId);
        match.Camera.Should().Be(camera);
        match.Margin.Should().BeGreaterThan(8);
    }

    /// <summary>A full lineup stands on 8–9 cells; the map must still be recognised (the overlay depends on it).</summary>
    [Trait("Category", "LocalScreenshot")]
    [Theory]
    [InlineData("snow_collapsed", "snow", BoardCamera.Collapsed)]
    [InlineData("desert_camo_expanded", "desert_camo", BoardCamera.Expanded)]
    [InlineData("palace_arrows_expanded", "palace_arrows", BoardCamera.Expanded)]
    public async Task Recognize_WithOperatorsStandingOnTheBoard(string frame, string mapId, BoardCamera camera)
    {
        var data = await LoadAsync();
        var recognizer = new BoardRecognizer(data);
        var bytes = Frame(frame);
        PaintCells(bytes, data.Cameras[camera],
            [(5, 3), (4, 3), (3, 3), (2, 3), (5, 0), (4, 0), (3, 1), (2, 2), (1, 3)]);
        var match = recognizer.Recognize(bytes);
        match.Should().NotBeNull();
        match!.Map.Id.Should().Be(mapId);
        Assert.Equal(camera, recognizer.ForMap(match.Map).Recognize(bytes)?.Camera);
    }

    /// <summary>Paints whole cells (and a bit above, where a sprite's head goes) in flat colours.</summary>
    private static void PaintCells(byte[] bmp, BoardProjection projection, (int Col, int Row)[] cells)
    {
        int width = BitConverter.ToInt32(bmp, 18), rawHeight = BitConverter.ToInt32(bmp, 22), height = Math.Abs(rawHeight);
        int offset = BitConverter.ToInt32(bmp, 10), bpp = BitConverter.ToInt16(bmp, 28) / 8, stride = (width * bpp + 3) & ~3;
        var rnd = new Random(7);
        foreach (var (c, r) in cells)
        {
            byte cr = (byte)rnd.Next(40, 230), cg = (byte)rnd.Next(40, 230), cb = (byte)rnd.Next(40, 230);
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    var (gc, gr) = projection.Unproject((x + 0.5) / width, (y + 0.5) / height);
                    if (gc < c + 0.05 || gc > c + 0.95 || gr < r - 0.4 || gr > r + 0.95) continue;
                    int i = offset + (rawHeight > 0 ? height - 1 - y : y) * stride + x * bpp;
                    bmp[i] = cb; bmp[i + 1] = cg; bmp[i + 2] = cr;
                }
        }
    }

    [Trait("Category", "LocalScreenshot")]
    [Fact]
    public async Task Recognize_RejectsTheMapIntroCamera()
    {
        var recognizer = new BoardRecognizer(await LoadAsync());
        recognizer.Recognize(Frame("map_intro")).Should().BeNull();
    }

    [Fact]
    public async Task Maps_AreCompleteAndRoutesWalkable()
    {
        var data = await LoadAsync();
        data.Maps.Should().HaveCount(10);
        data.Cameras.Should().ContainKeys(BoardCamera.Collapsed, BoardCamera.Expanded);
        data.Fingerprints.Keys.Should().BeEquivalentTo(data.Maps.Select(m => m.Id));
        foreach (var map in data.Maps)
        {
            map.ColumnCount.Should().Be(12, map.Id);
            map.RowCount.Should().Be(5, map.Id);
            map.Routes.Should().HaveCount(2, map.Id);
            foreach (var route in map.Routes)
            {
                map.At(route[^1]).Should().Be(BoardCellType.Defense, map.Id);
                for (int i = 1; i < route.Count; i++)
                    (Math.Abs(route[i].Col - route[i - 1].Col) + Math.Abs(route[i].Row - route[i - 1].Row))
                        .Should().Be(1, $"{map.Id} 路线应逐格相邻");
                // 敌人只走可部署的地面，以及出怪口一侧的花纹格（第 6 列，不可部署但能走）
                route.Where(c => c.Col != 6).Should().OnlyContain(
                    c => map.At(c) == BoardCellType.Ground || map.At(c) == BoardCellType.Special
                         || map.At(c) == BoardCellType.Spawn || map.At(c) == BoardCellType.Defense, map.Id);
            }
        }
    }

    [Fact]
    public async Task Projection_RoundTripsCells()
    {
        var data = await LoadAsync();
        foreach (var projection in data.Cameras.Values)
        {
            var (x, y) = projection.Project(3.5, 2.5);
            projection.CellAt(x, y).Should().Be(new BoardCell(3, 2));
            var (c, r) = projection.Unproject(x, y);
            c.Should().BeApproximately(3.5, 1e-6);
            r.Should().BeApproximately(2.5, 1e-6);
        }
    }

    [Fact]
    public async Task Palace_A3ThroughC3AreHighAndD3IsGround()
    {
        var palace = (await LoadAsync()).Find("palace")!;
        for (int row = 0; row < 3; row++)
            palace.At(new BoardCell(0, row)).Should().Be(BoardCellType.High);
        palace.At(new BoardCell(0, 3)).Should().Be(BoardCellType.Ground);
    }

    [Fact]
    public void CanDeploy_FollowsHighGroundRule()
    {
        GarrisonMap.CanDeploy(BoardCellType.High, melee: true).Should().BeFalse();
        GarrisonMap.CanDeploy(BoardCellType.High, melee: false).Should().BeTrue();
        GarrisonMap.CanDeploy(BoardCellType.Special, melee: true).Should().BeTrue();
        GarrisonMap.CanDeploy(BoardCellType.Blocked, melee: false).Should().BeFalse();
    }

    [Fact]
    public async Task Stabilizer_NeedsTwoFramesToSwitchAndSeveralToClear()
    {
        var data = await LoadAsync();
        var a = new BoardMatch(data.Maps[0], BoardCamera.Collapsed, 1, 10);
        var b = new BoardMatch(data.Maps[0], BoardCamera.Expanded, 1, 10);
        var s = new BoardMatchStabilizer { MissesBeforeClear = 3 };
        s.Observe(a).Should().BeFalse();
        s.Observe(a).Should().BeTrue();
        s.Current!.Camera.Should().Be(BoardCamera.Collapsed);
        s.Observe(b).Should().BeFalse();
        s.Observe(b).Should().BeTrue();
        s.Observe(null).Should().BeFalse();
        s.Observe(null).Should().BeFalse();
        s.Observe(null).Should().BeTrue();
        s.Current.Should().BeNull();
    }
}
