using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using System.Drawing;

namespace HongxueCompanion.Tests.Services;

public class FieldShapeReplayTests
{
    [Theory, Trait("Category", "LocalScreenshot")]
    [InlineData("14回合自己右战区商店展开", BoardCamera.Expanded, BoardSide.Right, false, 14, 13)]
    [InlineData("14回合右战区商店收起", BoardCamera.Collapsed, BoardSide.Right, false, 14, 16)]
    [InlineData("15回合自己左战区商店展开", BoardCamera.Expanded, BoardSide.Left, false, 15, 13)]
    [InlineData("双仙人掌boss回合商店展开", BoardCamera.Expanded, BoardSide.Left, false, 14, 4)]
    [InlineData("14回合队友1", BoardCamera.Collapsed, BoardSide.Left, true, 14, 0)]
    [InlineData("14回合队友2", BoardCamera.Collapsed, BoardSide.Right, true, 14, 0)]
    [InlineData("14回合队友3", BoardCamera.Collapsed, BoardSide.Left, true, 14, 0)]
    public async Task MovingBossManualRoster(string file, BoardCamera camera, BoardSide side,
        bool spectating, int round, int minimumNamed)
    {
        if (Environment.GetEnvironmentVariable("ASPASSISTANT_MOVING_BOSS") is not { } dir) return;
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = (await GarrisonBoardStore.LoadAsync(data))!;
        var image = ImageBytes.ToBmp(File.ReadAllBytes(Path.Combine(dir, file + ".png")));
        var pixels = BmpPixels.TryRead(image)!;
        var reader = new BoardRecognizer(maps);
        var match = reader.Recognize(pixels, out var bar);
        bool desert = file.StartsWith("双仙人掌", StringComparison.Ordinal);
        Assert.Null(bar);
        Assert.NotNull(match);
        Assert.Equal(desert ? "desert_crates" : "palace", match.Map.Id);
        Assert.Equal(camera, match.Camera);
        Assert.Equal(side, match.Side);
        Assert.Equal(side, reader.ForMap(match.Map).Recognize(pixels, out _, review: true)?.Side);
        Assert.Equal((!spectating, spectating), BoardRecognizer.BoardControls(pixels));
        if (side == BoardSide.Right)
        {
            Assert.NotNull(match.FieldProjection);
            Assert.Same(match.FieldProjection, match.OverlayProjection);
            var gate = match.FieldProjection.Project(-.5, 3.5);
            Assert.InRange(Math.Abs(gate.X * pixels.Width - (camera == BoardCamera.Expanded ? 764 : 826)), 0, 9);
            Assert.True(match.Margin >= reader.MinMargin);
        }
        using var ocr = new MaaOcrEngine(data);
        using var connection = new GameConnectionService(new() { Source = GameCaptureSource.Adb });
        int captures = 0, ownership = 0, corrections = 0;
        using var scanner = new OcrScannerService(() => { captures++; return image; },
            new HongxueCompanion.Core.GameModes.GarrisonProtocol.GarrisonOcrStrategy(),
            new ShopReader(ocr, []), ocr, new(), [], getConnection: () => connection)
        {
            EconomyReader = new(ocr), BoardRecognizer = reader, LiveReader = new(data, maps),
            SaveFieldReview = (_, _) => corrections++
        };
        scanner.FieldOwnershipChanged += _ => ownership++;
        Assert.StartsWith("上场", await scanner.ReadLiveFieldAsync());
        Assert.Equal(1, captures);
        var roster = scanner.LiveRoster;
        var observation = Assert.Single(roster.Observations);
        Assert.Equal(round, observation.Round);
        Assert.Equal(side, observation.Side);
        Assert.Equal(round, observation.ManualPreparation?.Round);
        Assert.Equal(spectating, observation.Spectating);
        Assert.Equal(!spectating, observation.PersonalBoard);
        if (spectating)
        {
            Assert.Empty(observation.Frame.Image);
            Assert.False(scanner.SyncDisplayedField(observation));
            Assert.False(scanner.SetLiveIdentity(roster.Units.First(), "夕"));
            await scanner.SavePlayerCorrectionAsync(observation, new(0, 0), "复核", [], "空格");
            Assert.Equal(0, corrections);
            Assert.Equal(0, ownership);
            if (side == BoardSide.Right)
            {
                image = ImageBytes.ToBmp(File.ReadAllBytes(Path.Combine(dir, "14回合右战区商店收起.png")));
                Assert.StartsWith("上场", await scanner.ReadLiveFieldAsync());
                Assert.True(Assert.Single(scanner.LiveRoster.Observations).PersonalBoard);
                Assert.Equal(1, ownership);
                Assert.False(scanner.SyncDisplayedField(observation));
            }
            return;
        }
        Assert.Equal(1, ownership);
        Assert.True(roster.Units.Count(unit => unit.Name != null) >= minimumNamed);
        var slots = roster.Units.Select(unit => unit.Mark.Slot).ToArray();
        string deployed = desert ? "A3 B3 B4 B6 C3 C4 D3 D4" : side == BoardSide.Right
            ? "B4 C3 C4 C5 D3 D4 D5 D6" : "A7 B5 B6 B7 B8 C6 C7 C8";
        Assert.Equal(deployed.Split(' '), slots.Where(s => !s.Bench).Select(s => s.ToString()).Order());
        Assert.Equal(desert ? [8, 9] : Enumerable.Range(2, 8), slots.Where(s => s.Bench).Select(s => s.Col).Order());
        if (side == BoardSide.Right)
        {
            Assert.Equal("斩业星熊", roster.Units.Single(u => u.Mark.Slot.ToString() == "B4").Name);
            Assert.Equal("夕", roster.Units.Single(u => u.Mark.Slot == new FieldSlot(2, -1)).Name);
        }
    }

    [Theory, Trait("Category", "LocalScreenshot")]
    [InlineData(1280, 720)]
    [InlineData(1600, 900)]
    [InlineData(1920, 1080)]
    public async Task AndroidBossRecoversBenchPortraitsAndAvoidsTheMaskedCasterBadge(int width, int height)
    {
        if (Environment.GetEnvironmentVariable("ASPASSISTANT_EMU_BOSS_FIELD") is not { } path) return;
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = (await GarrisonBoardStore.LoadAsync(data))!;
        using var source = new Bitmap(path);
        using var scaled = new Bitmap(source, width, height);
        var frame = BmpPixels.TryRead(ImageBytes.Encode(scaled))!;
        var board = new BoardRecognizer(maps).Recognize(frame)!;
        Assert.Equal("desert_camo", board.Map.Id);
        var marks = new LiveFieldReader(data, maps).Read(frame, board, identify: true, android: true);
        foreach (var (slot, name) in new (FieldSlot, string)[]
        {
            (new(5, 1), "妮芙"), (new(3, -1), "空弦"), (new(7, -1), "老鲤"), (new(8, -1), "华法琳")
        })
            Assert.Equal(name, Assert.Single(marks, mark => mark.Slot == slot).StandaloneName);
        Assert.Equal(10, marks.Count(mark => mark.Slot.Bench));
        Assert.NotEqual("Pith", Assert.Single(marks, mark => mark.Slot.ToString() == "D8").StandaloneName);
    }

    [Theory, Trait("Category", "LocalScreenshot")]
    [InlineData(1280, 720)]
    [InlineData(1600, 900)]
    [InlineData(1920, 1080)]
    public async Task DesktopBossKeepsItsOwnProjectionAndBenchAlignment(int width, int height)
    {
        if (Environment.GetEnvironmentVariable("ASPASSISTANT_DESERT_BOSS_FIELD") is not { } path) return;
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = (await GarrisonBoardStore.LoadAsync(data))!;
        using var source = new Bitmap(path);
        using var scaled = new Bitmap(source, width, height);
        var frame = BmpPixels.TryRead(ImageBytes.Encode(scaled))!;
        var board = new BoardRecognizer(maps).Recognize(frame)!;
        Assert.Equal("desert_camo", board.Map.Id);
        Assert.Equal(BoardSide.Left, board.Side);
        Assert.NotNull(board.FieldProjection);
        var marks = new LiveFieldReader(data, maps).Read(frame, board, identify: true);
        Assert.Null(Assert.Single(marks, mark => mark.Slot.ToString() == "C5").StandaloneName);
        Assert.Equal("空弦", Assert.Single(marks, mark => mark.Slot == new FieldSlot(3, -1)).StandaloneName);
        Assert.Equal(10, marks.Count(mark => mark.Slot.Bench));
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task DesertBossKeepsTheViBadgeAndTheBenchProgressGauge()
    {
        if (Environment.GetEnvironmentVariable("ASPASSISTANT_DESERT_BOSS_FIELD") is not { } path) return;
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = (await GarrisonBoardStore.LoadAsync(data))!;
        var frame = BmpPixels.TryRead(ImageBytes.ToBmp(File.ReadAllBytes(path)))!;
        var board = new BoardRecognizer(maps).Recognize(frame)!;
        Assert.Equal("desert_camo", board.Map.Id);
        Assert.Equal(BoardSide.Left, board.Side);
        Assert.NotNull(board.FieldProjection);
        var marks = new LiveFieldReader(data, maps).Read(frame, board, identify: true);
        foreach (var (slot, name) in new (FieldSlot, string)[]
        {
            (new(4, 2), "余"), (new(0, 3), "风絮"), (new(1, 3), "华法琳"), (new(3, -1), "空弦")
        })
            Assert.Equal(name, Assert.Single(marks, mark => mark.Slot == slot).StandaloneName);
        Assert.Null(Assert.Single(marks, mark => mark.Slot == new FieldSlot(2, 2)).StandaloneName);
        var tierSix = Assert.Single(marks, mark => mark.Slot == new FieldSlot(3, 2));
        Assert.Equal(6, tierSix.Tier);
        Assert.Equal("妮芙", tierSix.StandaloneName);
        Assert.Null(tierSix.Scores);
        Assert.Empty(tierSix.ShapeCandidates);
        Assert.Equal("仇白", Assert.Single(marks, mark => mark.Slot == new FieldSlot(2, 3)).ShapeCandidates[0].Name);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BenchCountPillKeepsSummonsFilteredButIgnoresProgressBar(bool summon)
    {
        using var frame = new Bitmap(192, 100);
        using var graphics = Graphics.FromImage(frame);
        graphics.Clear(Color.Gray);
        graphics.FillRectangle(Brushes.Black, 65, 36, 53, 29);
        if (summon)
        {
            using var stroke = new Pen(Color.White, 3);
            graphics.DrawLine(stroke, 72, 44, 81, 55);
            graphics.DrawLine(stroke, 81, 44, 72, 55);
            graphics.DrawLine(stroke, 92, 46, 98, 43);
            graphics.DrawLine(stroke, 98, 43, 98, 55);
            graphics.DrawLine(stroke, 93, 55, 103, 55);
        }
        else graphics.FillRectangle(Brushes.White, 73, 48, 27, 4);
        var pixels = BmpPixels.TryRead(ImageBytes.ToBmp(ImageBytes.Encode(frame)))!;
        Assert.Equal(summon, LiveFieldReader.HasSummonCount(pixels, new(40, 50, 3, 1, 32), 1));
    }

    [Fact]
    public async Task ManualScanDoesNotReuseAnEarlierBenchShape()
    {
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = (await GarrisonBoardStore.LoadAsync(data))!;
        var reader = new LiveFieldReader(data, maps);
        var board = new BoardMatch(maps.Find("desert_camo")!, BoardCamera.Expanded, 0, 10);
        var slot = new FieldSlot(0, -1);
        using var frame = new System.Drawing.Bitmap(1920, 1080);
        using var graphics = System.Drawing.Graphics.FromImage(frame);
        foreach (int tier in new[] { 1, 2 })
        {
            graphics.Clear(System.Drawing.Color.Black);
            using var badge = new System.Drawing.Bitmap(Path.Combine(data, "template", $"field-tier-{tier}.png"));
            graphics.DrawImage(badge, new System.Drawing.Rectangle(234, 589, 40, 40));
            var pixels = BmpPixels.TryRead(ImageBytes.Encode(frame))!;
            var readings = new Dictionary<FieldSlot, SlotReading>();
            var marks = reader.ReadWithTrace(pixels, board, true, true, CancellationToken.None, readings);
            Assert.Equal(tier, readings[slot].BadgeTier);
            Assert.DoesNotContain(marks, m => m.Slot == slot && m.StandaloneName != null);
        }
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task RoundNineEmptyBenchSurvivesAnAbsentReaderMark()
    {
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = (await GarrisonBoardStore.LoadAsync(data))!;
        var path = Path.Combine(AppContext.BaseDirectory, "TestData", "Board", "short-field-r9.png");
        var pixels = BmpPixels.TryRead(ImageBytes.ToBmp(File.ReadAllBytes(path)))!;
        var board = new BoardRecognizer(maps).Recognize(pixels)!;
        var reader = new LiveFieldReader(data, maps);
        var state = new LiveFieldState((await new JsonDataStore(data).LoadOperatorsAsync()).ToDictionary(o => o.Name, o => o.Tier));
        FieldMark Sample(FieldSlot slot) => reader.SampleManualSlot(pixels, board, slot, 0);
        var initial = reader.Read(pixels, board, true, true);
        state.Observe(board.Map.Id, 9, initial, 0, sampleSlot: Sample);
        var target = state.Roster.Units.Single(u => u.Mark.Slot.ToString() == "整备区右起第4席");
        Assert.Equal("赫德雷", target.Name);
        Assert.True(state.MarkEmpty(target, Sample(target.Mark.Slot)));
        var filtered = reader.Read(pixels, board, true, true, excluded: new HashSet<string> { "赫德雷" });
        Assert.DoesNotContain(filtered, m => m.Slot == target.Mark.Slot);
        state.Observe(board.Map.Id, 9, filtered, 1, sampleSlot: Sample);
        var restored = reader.Read(pixels, board, true, true);
        Assert.Contains(restored, m => m.Slot == target.Mark.Slot);
        state.Observe(board.Map.Id, 9, restored, 2, sampleSlot: Sample);
        Assert.DoesNotContain(state.Roster.Units, u => u.Mark.Slot == target.Mark.Slot);
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task PalaceRosmontisAndBenchOnRecordedRounds()
    {
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = (await GarrisonBoardStore.LoadAsync(data))!;
        var reader = new LiveFieldReader(data, maps);
        var board = new BoardRecognizer(maps);
        var state = new LiveFieldState((await new JsonDataStore(data).LoadOperatorsAsync())
            .ToDictionary(op => op.Name, op => op.Tier));
        long now = 0;
        foreach (var (round, image, slot) in new[] { (9, "r9", new FieldSlot(3, -1)), (10, "r10", new FieldSlot(1, 1)),
            (12, "r12", new FieldSlot(2, 0)), (12, "r12-overlay", new FieldSlot(2, 0)) })
        {
            var file = Path.Combine(AppContext.BaseDirectory, "TestData", "Board", $"palace-rosmontis-{image}.png");
            var pixels = BmpPixels.TryRead(ImageBytes.ToBmp(File.ReadAllBytes(file)))!;
            var match = board.Recognize(pixels)!;
            for (int scan = 0; scan < 2; scan++)
            {
                var marks = reader.Read(pixels, match, true, force: scan == 0);
                Assert.Equal(slot, Assert.Single(marks, m => m.StandaloneName == "迷迭香").Slot);
                state.Observe(match.Map.Id, round, marks, now += 1000);
                Assert.Equal(slot, Assert.Single(state.Roster.Units, u => u.Name == "迷迭香").Mark.Slot);
                if (round == 12)
                {
                    Assert.Equal(new[] { 1, 4, 0, 4, 0, 6, 2, 3, 4, 1 }, Enumerable.Range(0, 10)
                        .Select(col => marks.SingleOrDefault(m => m.Slot == new FieldSlot(col, -1))?.Tier ?? 0));
                    Assert.Equal("余", state.Roster.Units.Single(u => u.Mark.Slot == new FieldSlot(1, -1)).Name);
                }
            }
        }
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task ReviewOrderOnRecordedBoards()
    {
        if (Environment.GetEnvironmentVariable("ASPASSISTANT_REVIEW_EXCLUSIONS") is not { } exclusions) return;
        string desert = Environment.GetEnvironmentVariable("ASPASSISTANT_DESERT_REPLAY")!;
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = (await GarrisonBoardStore.LoadAsync(data))!;
        var store = new JsonDataStore(data);
        var operators = (await store.LoadOperatorsAsync()).ToDictionary(op => op.Name);
        var custom = await store.LoadCustomOperatorsAsync();
        var selected = await new SettingsManager(Path.GetDirectoryName(exclusions)!).LoadCustomOperatorSelectionAsync();
        foreach (var op in custom)
        {
            op.IsSelectedCustom = selected.Contains(op.Name);
            operators.Add(op.Name, op);
        }
        using var ocr = new MaaOcrEngine(data);
        using var connection = new GameConnectionService(new() { Source = GameCaptureSource.Adb });
        var rows = new List<string>();
        foreach (var scenario in new[] { "本局", "short-field-r10", "short-field-r6", "cactus-field-r4", "cactus-field-r6", "city-round9-four-marks" })
        {
            byte[] image = [];
            using var scanner = new OcrScannerService(() => image, new HongxueCompanion.Core.GameModes.GarrisonProtocol.GarrisonOcrStrategy(),
                new ShopReader(ocr, []), ocr, new(), [], getConnection: () => connection)
            {
                EconomyReader = new(ocr), BoardRecognizer = new(maps), LiveReader = new(data, maps),
                FieldTiers = operators.ToDictionary(p => p.Key, p => p.Value.Tier)
            };
            var banned = scenario == "本局" ? File.ReadAllLines(exclusions).ToHashSet() : new HashSet<string>();
            scanner.SetReviewExclusions(banned);
            foreach (var file in scenario == "本局" ? new[] { "091641", "092149", "092304", "093453" } : new[] { scenario })
            {
                image = File.ReadAllBytes(scenario == "本局" ? Path.Combine(desert, $"board-{file}.png") :
                    Path.Combine(AppContext.BaseDirectory, "TestData", "Board", file + ".png"));
                await scanner.ReadLiveFieldAsync(ownBoard: true);
                var roster = scanner.LiveRoster;
                Assert.NotEmpty(roster.Units);
                var state = (LiveFieldState)typeof(OcrScannerService).GetField("_liveState",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(scanner)!;
                var known = state.KnownReviewNames();
                var observation = roster.Observations[^1];
                var pixels = BmpPixels.TryRead(ImageBytes.ToBmp(image))!;
                if (scenario == "本局")
                {
                    var counter = await ocr.RecognizeRegionAsync(image, pixels.Width*82/100, pixels.Height*53/100,
                        pixels.Width*18/100, pixels.Height*13/100);
                    var digit = await ocr.RecognizeLineAsync(image, pixels.Width*983/1000, pixels.Height*574/1000,
                        pixels.Width*12/1000, pixels.Height*30/1000);
                    rows.Add($"{file} HUD={string.Join(" ", counter.Select(w => w.Text))} digit={string.Join(" ",digit.Select(w=>w.Text))}");
                }
                foreach (var unit in roster.Units.Where(u => u.Name == null))
                {
                    var mark = unit.Mark;
                    var slot = mark.Slot;
                    var board = scanner.BoardRecognizer.Recognize(pixels)!;
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    var ranked = scanner.GetLiveReviewCandidates(unit);
                    var reviewMs = watch.Elapsed.TotalMilliseconds;
                    var parts = scanner.LiveReader.ReviewVisibleParts(pixels, mark, known);
                    var heads = scanner.LiveReader.RankReviewCandidates(pixels, board, slot, banned);
                    var body = scanner.LiveReader.ReviewVisibleBody(pixels, mark, observation.Readings[slot].BadgeTier, roster.Units.Select(u=>u.Mark.Slot));
                    var shape = state.ReviewShapeCandidates(mark, banned);
                    var panel = (unit.Suggestion is {} hint ? new[]{hint.Name} : Array.Empty<string>()).Concat(ranked)
                        .Distinct().Where(n=>!banned.Contains(n) && operators.TryGetValue(n,out var op) && op.IsAvailableForSelection).Take(4);
                    rows.Add($"{file} {slot} review={reviewMs:F1}ms top={string.Join("、",ranked)} panel={string.Join("、",panel)} head={string.Join("、",heads)} body={body} parts={string.Join("、",parts)} shape={string.Join("、",shape)} raw={string.Join("、",mark.ShapeCandidates.Select(c=>c.Name))}");
                }
                if (file == "091641")
                    foreach (var (slot,name) in new[] { ("A5","烈夏"),("A6","摆渡人") })
                        Assert.True(scanner.SetLiveIdentity(roster.Units.Single(u=>u.Mark.Slot.ToString()==slot),name));
                if (file == "092149") state.RecordConfirmedPurchases(["摆渡人"]);
                if (file == "092304")
                    foreach (var (slot,name) in new[] { ("A4","折桠"),("A7","青枳") })
                        Assert.True(scanner.SetLiveIdentity(roster.Units.Single(u=>u.Mark.Slot.ToString()==slot),name));
            }
        }
        File.WriteAllLines(Path.Combine(TestOutput.Directory,"review-order.txt"), rows);
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task DesertA4ReadsTierAndNameOnEachIndependentFrame()
    {
        if (Environment.GetEnvironmentVariable("ASPASSISTANT_DESERT_REPLAY") is not { } directory) return;
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = (await GarrisonBoardStore.LoadAsync(data))!;
        foreach (var (time, name) in new[] { ("091641", "烈夏"), ("092149", "折桠"), ("092304", "折桠") })
        {
            var reader = new LiveFieldReader(data, maps);
            var image = File.ReadAllBytes(Path.Combine(directory, $"board-{time}.png"));
            var pixels = BmpPixels.TryRead(ImageBytes.ToBmp(image))!;
            var board = new BoardRecognizer(maps).Recognize(pixels)!;
            var readings = new Dictionary<FieldSlot, SlotReading>();
            var a4 = reader.ReadWithTrace(pixels, board, true, true, CancellationToken.None, readings)
                .Single(m => m.Slot.ToString() == "A4");
            Assert.Equal(1, readings[a4.Slot].BadgeTier);
            Assert.Equal(1, a4.Tier);
            Assert.Equal(name, a4.StandaloneName);
        }
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task TopRowAcceptsTheGoldNumeralFromTheRecordedBossRound()
    {
        if (Environment.GetEnvironmentVariable("ASPASSISTANT_DESERT_REPLAY") is not { } directory) return;
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var maps = (await GarrisonBoardStore.LoadAsync(data))!;
        using var boardImage = new System.Drawing.Bitmap(Path.Combine(directory, "board-092304.png"));
        using var bossImage = new System.Drawing.Bitmap(Path.Combine(directory, "enemy-2-0.png"));
        // The recording has a genuine gold V lower on the board. Put just that badge
        // at the contested top-row location to exercise the same recognition branch.
        using (var graphics = System.Drawing.Graphics.FromImage(boardImage))
            graphics.DrawImage(bossImage, new System.Drawing.Rectangle(628, 125, 30, 30),
                new System.Drawing.Rectangle(664, 189, 33, 33), System.Drawing.GraphicsUnit.Pixel);
        var pixels = BmpPixels.TryRead(ImageBytes.ToBmp(ImageBytes.Encode(boardImage)))!;
        var board = new BoardRecognizer(maps).Recognize(pixels)!;
        var readings = new Dictionary<FieldSlot, SlotReading>();
        new LiveFieldReader(data,maps).ReadWithTrace(pixels,board,true,true,CancellationToken.None,readings);
        Assert.Equal(5, readings.Single(r=>r.Key.ToString()=="A4").Value.BadgeTier);
    }

    [Fact, Trait("Category", "LocalScreenshot")]
    public async Task DesertCopiesRetainNamesAcrossObservedMove()
    {
        if (Environment.GetEnvironmentVariable("ASPASSISTANT_DESERT_REPLAY") is not { } dir) return;
        var data=Path.Combine(AppContext.BaseDirectory,"data");
        var maps=(await GarrisonBoardStore.LoadAsync(data))!;
        var reader=new LiveFieldReader(data,maps);
        var state=new LiveFieldState((await new JsonDataStore(data).LoadOperatorsAsync())
            .GroupBy(o=>o.Name).ToDictionary(g=>g.Key,g=>g.First().Tier));
        void Observe(string time,int round)
        {
            var px=BmpPixels.TryRead(ImageBytes.ToBmp(File.ReadAllBytes(Path.Combine(dir,$"board-{time}.png"))))!;
            var match=new BoardRecognizer(maps).Recognize(px)!;
            state.Observe(match.Map.Id,round,reader.Read(px,match,true,true),round*60000);
        }
        Observe("091641",2);
        foreach (var (slot,name) in new[] { ("A4","烈夏"),("A5","烈夏"),("A6","摆渡人") })
        {
            var u=state.Roster.Units.Single(u=>u.Mark.Slot.ToString()==slot);
            Assert.True(state.Confirm(u.Id,u.Mark.Slot,name,true));
        }
        Observe("092149",3);
        Assert.Equal("折桠",state.Roster.Units.Single(u=>u.Mark.Slot.ToString()=="A4").Name);
        Assert.Equal("烈夏",state.Roster.Units.Single(u=>u.Mark.Slot.ToString()=="A5").Name);
        Assert.Equal("烈夏",state.Roster.Units.Single(u=>u.Mark.Slot.ToString()=="B7").Name);
        Assert.Equal("摆渡人",state.Roster.Units.Single(u=>u.Mark.Slot.ToString()=="A6").Name);
    }

    [Theory, Trait("Category", "LocalScreenshot")]
    [InlineData("092304",7)]
    [InlineData("093453",8)]
    public async Task DesertTopRowKeepsBothAdjacentOperators(string time,int deployed)
    {
        if (Environment.GetEnvironmentVariable("ASPASSISTANT_DESERT_REPLAY") is not { } directory) return;
        var data=Path.Combine(AppContext.BaseDirectory,"data");
        var maps=(await GarrisonBoardStore.LoadAsync(data))!;
        var reader=new LiveFieldReader(data,maps);
        var pixels=BmpPixels.TryRead(ImageBytes.ToBmp(File.ReadAllBytes(Path.Combine(directory,$"board-{time}.png"))))!;
        var board=new BoardRecognizer(maps).Recognize(pixels)!;
        var readings=new Dictionary<FieldSlot,SlotReading>();
        var watch=System.Diagnostics.Stopwatch.StartNew();
        var marks=reader.ReadWithTrace(pixels,board,true,true,CancellationToken.None,readings);
        File.WriteAllText(Path.Combine(TestOutput.Directory,$"desert-field-{time}.txt"),
            $"{watch.ElapsedMilliseconds}ms "+string.Join("; ",marks.Select(m=>$"{m.Slot}: {m.StandaloneName}")));
        Assert.Contains(marks,m=>m.Slot.ToString()=="A5" && m.StandaloneName=="摆渡人");
        Assert.Contains(marks,m=>m.Slot.ToString()=="A6" && m.StandaloneName=="摆渡人");
        Assert.Equal(deployed,marks.Count(m=>!m.Slot.Bench));
    }

    [Trait("Category","LocalScreenshot")]
    [Theory]
    [InlineData("cactus-field-r4","A5","灰喉")]
    [InlineData("short-field-r10","D7",null)]
    [InlineData("short-field-r6","整备区右起第1席",null)]
    public async Task VisibleBodyCanPromoteAReviewCandidateWithoutNamingTheSlot(string fixture,string slot,string? expected)
    {
        var data=Path.Combine(AppContext.BaseDirectory,"data");
        var maps=(await GarrisonBoardStore.LoadAsync(data))!;
        using var dataWithoutModel=new FieldRulesData();
        using var rules=new LiveFieldReader(dataWithoutModel.DirectoryPath,maps);
        using var reader=new LiveFieldReader(data,maps);
        var image=File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"TestData","Board",fixture+".png"));
        var pixels=BmpPixels.TryRead(ImageBytes.ToBmp(image))!;
        var board=new BoardRecognizer(maps).Recognize(pixels)!;
        var readings=new Dictionary<FieldSlot,SlotReading>();
        var marks=rules.ReadWithTrace(pixels,board,true,true,CancellationToken.None,readings);
        var target=Assert.Single(marks,m=>m.Slot.ToString()==slot);
        Assert.Equal(expected??"蛇屠箱",reader.Read(pixels,board,true,true).Single(m=>m.Slot==target.Slot).StandaloneName);
        Assert.Null(target.StandaloneName);
        Assert.Equal(expected,reader.ReviewVisibleBody(pixels,target,readings[target.Slot].BadgeTier,marks.Select(m=>m.Slot)));
        Assert.Null(target.StandaloneName);
    }

    [Trait("Category","LocalScreenshot")]
    [Theory]
    [InlineData(6,"整备区右起第1席")]
    [InlineData(10,"D7")]
    public async Task UnnamedSnakeCanBeReviewedFromTheCapturedFrame(int round,string slot)
    {
        var data=Path.Combine(AppContext.BaseDirectory,"data");
        var maps=(await GarrisonBoardStore.LoadAsync(data))!;
        using var dataWithoutModel=new FieldRulesData();
        using var rules=new LiveFieldReader(dataWithoutModel.DirectoryPath,maps);
        using var reader=new LiveFieldReader(data,maps);
        var image=File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"TestData","Board",$"short-field-r{round}.png"));
        var pixels=BmpPixels.TryRead(ImageBytes.ToBmp(image))!;
        var board=new BoardRecognizer(maps).Recognize(pixels)!;
        var mark=Assert.Single(rules.ReadWithTrace(pixels,board,true,true,default,null),m=>m.Slot.ToString()==slot);
        Assert.Null(mark.StandaloneName);
        Assert.DoesNotContain(mark.ShapeCandidates,c=>c.Name=="蛇屠箱");
        Assert.Equal("蛇屠箱",reader.ReviewVisibleParts(pixels,mark,new HashSet<string>{"蛇屠箱"})[0]);
        Assert.Null(mark.StandaloneName);
        Assert.Equal("蛇屠箱",reader.Read(pixels,board,true,true).Single(m=>m.Slot==mark.Slot).StandaloneName);
    }

    [Trait("Category","LocalScreenshot")]
    [Fact]
    public async Task CovenantSupportPoseUsesTheInGameNameOnBoardAndBench()
    {
        const string support="盟约·辅助干员";
        var data=Path.Combine(AppContext.BaseDirectory,"data");
        var maps=(await GarrisonBoardStore.LoadAsync(data))!;
        using var dataWithoutModel=new FieldRulesData();
        using var rules=new LiveFieldReader(dataWithoutModel.DirectoryPath,maps);
        using var reader=new LiveFieldReader(data,maps);
        var board=new BoardRecognizer(maps);
        var state=new LiveFieldState(new Dictionary<string,int>{{support,3},{"Miss.Christine",2}});
        foreach (int round in new[]{3,5,9,10})
        {
            var image=File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"TestData","Board",$"short-field-r{round}.png"));
            var pixels=BmpPixels.TryRead(ImageBytes.ToBmp(image))!;
            var match=board.Recognize(pixels)!;
            var marks=round==3?rules.Read(pixels,match,true,true):reader.Read(pixels,match,true,true);
            var d4=Assert.Single(marks,m=>m.Slot.ToString()=="D4");
            state.Observe(match.Map.Id,round,marks,round*60000);
            var unit=Assert.Single(state.Roster.Units,u=>u.Mark.Slot==d4.Slot);
            if (round==3)
            {
                Assert.Null(d4.StandaloneName);
                Assert.Equal(support,reader.Read(pixels,match,true,true).Single(m=>m.Slot==d4.Slot).StandaloneName);
                Assert.Equal(support,state.ReviewShapeCandidates(d4)[0]);
                Assert.True(state.Confirm(unit.Id,d4.Slot,support,true));
                continue;
            }
            string expected=round==5?support:"Miss.Christine";
            Assert.Equal(expected,d4.StandaloneName);
            Assert.Equal(expected,unit.Name);
            if (round==10)
                Assert.Equal(support,Assert.Single(marks,m=>m.Slot==new FieldSlot(8,-1)).StandaloneName);
        }
    }

    [Trait("Category","LocalScreenshot")]
    [Theory]
    [InlineData(5,"B6","Miss.Christine",false,8,1)]
    [InlineData(9,"整备区右起第4席","赫德雷",true,8,8)]
    [InlineData(10,"整备区右起第6席","赫德雷",true,8,9)]
    public async Task SingleFrameKeepsLowSpritesAndBadgedBenchSeats(int round,string slot,string name,
        bool automaticName,int deployed,int benched)
    {
        var data=Path.Combine(AppContext.BaseDirectory,"data");
        var maps=(await GarrisonBoardStore.LoadAsync(data))!;
        using var dataWithoutModel=new FieldRulesData();
        using var rules=new LiveFieldReader(dataWithoutModel.DirectoryPath,maps);
        using var reader=new LiveFieldReader(data,maps);
        var image=File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"TestData","Board",$"short-field-r{round}.png"));
        var pixels=BmpPixels.TryRead(ImageBytes.ToBmp(image))!;
        var board=new BoardRecognizer(maps).Recognize(pixels)!;
        var marks=rules.ReadWithTrace(pixels,board,true,true,default,null);
        var target=Assert.Single(marks,m=>m.Slot.ToString()==slot);
        Assert.Equal(automaticName?name:null,target.StandaloneName);
        Assert.Equal(name,target.ShapeCandidates[0].Name);
        Assert.Equal(deployed,marks.Count(m=>!m.Slot.Bench));
        Assert.Equal(benched,marks.Count(m=>m.Slot.Bench));
        Assert.DoesNotContain(marks,m=>m.Slot==new FieldSlot(0,-1));
        Assert.Equal(marks.Select(m=>m.Slot.ToString()).Order(),
            reader.Read(pixels,board,false).Select(m=>m.Slot.ToString()).Order());
        var primary=reader.Read(pixels,board,true,true);
        Assert.Equal(marks.Select(m=>m.Slot.ToString()).Order(),primary.Select(m=>m.Slot.ToString()).Order());
        Assert.Equal(name,primary.Single(m=>m.Slot==target.Slot).StandaloneName);
        var repeated=Assert.Single(rules.Read(pixels,board,true),m=>m.Slot.ToString()==slot);
        Assert.Equal(automaticName?name:null,repeated.StandaloneName);
        Assert.Equal(name,repeated.ShapeCandidates[0].Name);
        if (target.Slot.Bench) Assert.Same(target.ShapeCandidates,repeated.ShapeCandidates);
        if (round==9)
        {
            var nextImage=File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"TestData","Board","short-field-r9-repeat.png"));
            var nextPixels=BmpPixels.TryRead(ImageBytes.ToBmp(nextImage))!;
            var changed=Assert.Single(rules.Read(nextPixels,board,true),m=>m.Slot==target.Slot);
            Assert.NotSame(target.ShapeCandidates,changed.ShapeCandidates);
            Assert.Equal(name,changed.StandaloneName);
        }
        if (round!=5) return;
        var state=new LiveFieldState(new Dictionary<string,int>{{name,2}});
        state.Observe(board.Map.Id,4,[],0);
        state.RecordConfirmedPurchases([name]);
        state.Observe(board.Map.Id,5,marks,60000);
        Assert.Equal(name,Assert.Single(state.Roster.Units,u=>u.Mark.Slot==target.Slot).Name);
    }

    [Fact]
    public void PurchaseNeedsDistinctVisualEvidenceAndExpiresOnSaleOrGameEnd()
    {
        const string cat="Miss.Christine";
        var state=new LiveFieldState(new Dictionary<string,int>{{cat,2},{"星极",2}});
        var candidate=new FieldShapeLibrary.Candidate(cat,2,.79);
        var mark=new FieldMark(new(3,1),2,new(200,160),new byte[90],null);
        var visible=mark with { LowPose=candidate,ShapeCandidates=[candidate] };
        state.RecordConfirmedPurchases([cat]);
        state.Observe("desert_camo",4,[mark],10);
        Assert.Null(Assert.Single(state.Roster.Units).Name);
        state.Observe("desert_camo",5,[visible,visible with {Slot=new(5,0)}],60000);
        Assert.All(state.Roster.Units,u=>Assert.Null(u.Name));
        state.LimitMembers(cat,0);
        state.Observe("desert_camo",6,[visible],120000);
        Assert.Null(Assert.Single(state.Roster.Units).Name);
        state.RecordConfirmedPurchases([cat]);
        state.Clear();
        state.Observe("desert_camo",1,[visible],180000);
        Assert.Null(Assert.Single(state.Roster.Units).Name);
        var unit=Assert.Single(state.Roster.Units);
        Assert.True(state.Confirm(unit.Id,unit.Mark.Slot,"星极",true));
        state.RecordConfirmedPurchases([cat]);
        state.Observe("desert_camo",2,[visible],240000);
        Assert.Equal("星极",Assert.Single(state.Roster.Units).Name);
    }

    [Trait("Category","LocalScreenshot")]
    [Fact]
    public async Task ColdScanLeavesConflictingSparseNameOpenForReview()
    {
        var path=Path.Combine(AppContext.BaseDirectory,"data");
        var maps=(await GarrisonBoardStore.LoadAsync(path))!;
        var source=Path.Combine(AppContext.BaseDirectory,"TestData","Board","redfloor-memory-r9.png");
        var pixels=BmpPixels.TryRead(ImageBytes.ToBmp(File.ReadAllBytes(source)))!;
        var match=new BoardRecognizer(maps).Recognize(pixels)!;
        using var reader=new LiveFieldReader(path,maps);
        using var dataWithoutModel=new FieldRulesData();
        using var rules=new LiveFieldReader(dataWithoutModel.DirectoryPath,maps);
        var mark=rules.ReadWithTrace(pixels,match,true,true,default,null).Single(m=>m.Slot.ToString()=="B7");
        Assert.Null(mark.StandaloneName);
        Assert.Contains("摆渡人",new LiveFieldState(new Dictionary<string,int>()).ReviewShapeCandidates(mark));
        Assert.Equal("摆渡人",reader.Read(pixels,match,true,true).Single(m=>m.Slot==mark.Slot).StandaloneName);
    }

    [Trait("Category","LocalScreenshot")]
    [Theory]
    [InlineData("palace",3,"A6 A7 B5 B6 B7","A6=灰喉 B5=灰喉 B7=慕斯")]
    [InlineData("palace",7,"A5 A6 A7 B5 B6 B7 B8 C7","B6=折桠")]
    [InlineData("palace",11,"B5 B6 B7 B8 C4 C5 C6 C7","C4=霍尔海雅")]
    [InlineData("cactus",4,"A5 A6 A7 B5 B7 C5","B7=幽灵鲨")]
    [InlineData("cactus",6,"A5 A6 A7 B5 B6 B7 C5 C6","A7=幽灵鲨 C6=莎草")]
    public async Task SingleFrameFindsDeployedCells(string map,int round,string occupied,string identities)
    {
        var path=Path.Combine(AppContext.BaseDirectory,"data");
        var maps=(await GarrisonBoardStore.LoadAsync(path))!;
        var reader=new LiveFieldReader(path,maps);
        var image=File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"TestData","Board",$"{map}-field-r{round}.png"));
        var pixels=BmpPixels.TryRead(ImageBytes.ToBmp(image))!;
        var board=new BoardRecognizer(maps).Recognize(pixels)!;
        var marks=reader.Read(pixels,board,true,true).Where(m=>!m.Slot.Bench).ToDictionary(m=>m.Slot.ToString());
        Assert.Equal(occupied.Split(' '),marks.Keys.Order().ToArray());
        foreach (string entry in identities.Split(' '))
        {
            var pair=entry.Split('=');
            Assert.Equal(pair[1],marks[pair[0]].StandaloneName);
        }
        var review=reader.Read(pixels,board,false).Where(m=>!m.Slot.Bench).Select(m=>m.Slot.ToString()).Order();
        Assert.Equal(occupied.Split(' '),review);
    }

    [Trait("Category","LocalScreenshot")]
    [Fact]
    public async Task ExclusionFiltersCandidatesAndInvalidatesCache()
    {
        var path=Path.Combine(AppContext.BaseDirectory,"data");
        var maps=(await GarrisonBoardStore.LoadAsync(path))!;
        var reader=new LiveFieldReader(path,maps);
        var image=File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"TestData","Board","short-field-r9.png"));
        var pixels=BmpPixels.TryRead(ImageBytes.ToBmp(image))!;
        var board=new BoardRecognizer(maps).Recognize(pixels)!;

        var initial=reader.Read(pixels,board,true,true).Single(m=>m.Slot.ToString()=="整备区右起第4席");
        Assert.Equal("赫德雷",initial.StandaloneName);

        var excluded=new HashSet<string>(StringComparer.Ordinal) { "赫德雷" };
        var filtered=reader.Read(pixels,board,true,false,CancellationToken.None,excluded).FirstOrDefault(m=>m.Slot.ToString()=="整备区右起第4席");
        Assert.True(filtered is null || (filtered.StandaloneName!="赫德雷" && filtered.ShapeCandidates.All(c=>c.Name!="赫德雷")));

        var restored=reader.Read(pixels,board,true,false,CancellationToken.None,null).Single(m=>m.Slot.ToString()=="整备区右起第4席");
        Assert.Equal("赫德雷",restored.StandaloneName);
    }
}

