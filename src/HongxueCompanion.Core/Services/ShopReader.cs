// Modified for ASP Assistant Regulation on 2026-11-09; see NOTICE.
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

internal readonly record struct ShopUpgrade(int Center, double Pitch, bool Maxed);

internal sealed record ShopLayout(int Width, int Height, GameShopTheme Theme, int RightmostLeft, double Pitch)
{
    internal static double StandardPitch(double width, double height) => Math.Min(height, width * 9 / 16) * .225;
    internal bool Estimated { get; init; }
    // Protocol slot zero stays next to the controls, even when a bonus extends the shelf to the left.
    internal (double Left, double Width) Slot(int index) => ((RightmostLeft - index * Pitch) / Width, Pitch / Width);
    internal bool Fits(int count) => count is >= 4 and <= 6 && RightmostLeft + Pitch <= Width &&
        RightmostLeft - (count - 1) * Pitch >= 0;
    internal double NameTop => 1 - Pitch * (Theme == GameShopTheme.Terminal ? .28 : .3365) / Height;
    internal double NameHeight => Pitch * (Theme == GameShopTheme.Terminal ? .118 : .1365) / Height;
}

// Marker bounds may scroll inside the slot. Keep the measured card geometry separately.
internal sealed class ShopOffer : ShopItem
{
    internal (double Left, double Width) Slot { get; set; }
    internal GameShopTheme? Theme { get; set; }
}

/// <summary>
/// Reads the shop's bottom name strip, independently of card colour and slot count.
/// Uses the selected game's name band and colour preprocessing.
/// Gold light on an operator is not evidence of an elite upgrade.
/// </summary>
public sealed class ShopReader(IOcrEngine engine, IReadOnlyList<string> catalogNames)
{
    private readonly string[] _names = catalogNames.OrderByDescending(n => n.Length).ToArray();
    private volatile GameShopTheme _theme = GameShopTheme.Terminal;
    public GameShopTheme Theme { get => _theme; set => _theme = value; }
    public bool IsShopOpen { get; private set; }
    public string DiagnosticText { get; private set; } = "";
    private (double X, double Y, double Width, double Height) _controlRegion;
    private ShopLayout? _lockedLayout;
    internal bool HasLockedLayout => _lockedLayout != null;
    private ShopButton? _openButton;
    internal ShopButton? OpenButton => _openButton;
    private (int Width, int Height, GameShopTheme Theme, byte[] Digest)? _closedShop;
    private (double Left, double Width)[] _cardSlots = [];
    internal IReadOnlyList<(double Left, double Width)> Slots => _cardSlots;
    internal ShopUpgrade? Upgrade { get; private set; }

    // Keep samples from the actual OCR frame. A hit must never move the baseline or its deadline.
    private sealed record ShopSample(int Width, int Height, GameShopTheme Theme, string[] Names,
        long Tick, Rectangle[] Bands, int[] Colors, IReadOnlyList<ShopItem> Items);
    private ShopSample? _sample;
    internal const int RefreshIntervalMs = 8000;

    internal bool HasFreshRead(long tick, IReadOnlyList<string> names) =>
        _sample is { } last && tick >= last.Tick && tick - last.Tick < RefreshIntervalMs &&
        last.Theme == Theme && last.Names.SequenceEqual(names);

    internal IReadOnlyList<ShopItem>? TryReuse(BmpPixels pixels, long tick, IReadOnlyList<string> names)
    {
        if (!HasFreshRead(tick, names) || _sample is not { } last ||
            pixels.Width != last.Width || pixels.Height != last.Height ||
            SampleShop(pixels, last.Bands, last.Colors) == null) return null;
        // A sale can reveal an empty slot before the name has finished fading.
        foreach (var item in last.Items)
            if (item is ShopOffer { Slot.Width: > 0 } && ShopPurchaseDetector.IsEmpty(pixels, item))
                return null;
        return last.Items;
    }

    private Rectangle[] SampleBands(int w, int h, IReadOnlyList<ShopItem> cards)
    {
        if (!IsShopOpen)
            return [Rectangle.FromLTRB((int)(w * .84), (int)(h * .87), w, (int)(h * .98))];

        // The bench, portraits, glowing card borders and refresh icon move independently.
        // Include empty slots too so a new offer in a sold slot wakes the reader.
        // Anchor the core of the row to the actual OCR boxes, including at non-default UI scales.
        var row = cards.Select(c => c.OcrRegion).OrderBy(r => r.Y + r.Height / 2).ElementAt(cards.Count / 2);
        double center = (row.Y + row.Height / 2) * h;
        double radius = Math.Clamp(row.Height * h * .4, h * .008, h * .014);
        int top = (int)Math.Floor(center - radius), bottom = (int)Math.Ceiling(center + radius);
        var bands = new List<Rectangle>();
        foreach (var slot in _cardSlots)
        {
            bands.Add(Rectangle.FromLTRB((int)((slot.Left + .10 * slot.Width) * w), top,
                (int)((slot.Left + .90 * slot.Width) * w), bottom));
        }
        if (_cardSlots.Length == 0)
            bands.Add(Rectangle.FromLTRB(0, top, (int)(w * .84), bottom));
        var button = _controlRegion;
        bands.Add(Rectangle.FromLTRB((int)(button.X * w), (int)(button.Y * h),
            (int)((button.X + button.Width) * w), (int)((button.Y + button.Height) * h)));
        var frame = new Rectangle(0, 0, w, h);
        return bands.Select(band => Rectangle.Intersect(band, frame)).ToArray();
    }

    private int[]? SampleShop(BmpPixels pixels, Rectangle[] bands, int[]? previous = null)
    {
        // Sample short names densely enough to distinguish a replacement from edge jitter.
        bool open = IsShopOpen;
        int step = Math.Max(1, pixels.Height / (open ? 360 : 180));
        var colors = previous ?? new int[bands.Sum(b => ((b.Width + step - 1) / step) * ((b.Height + step - 1) / step))];
        int i = 0, difference = 0, changed = 0;
        for (int bandIndex = 0; bandIndex < bands.Length; bandIndex++)
        {
            var band = bands[bandIndex];
            int flips = 0, oldInk = 0, newInk = 0, stableCore = 0, faintFlips = 0;
            bool darkLetters = bandIndex < bands.Length - 1 && Theme == GameShopTheme.Closure;
            for (int y = band.Top; y < band.Bottom; y += step)
                for (int x = band.Left; x < band.Right; x += step)
                {
                    int color = pixels.Color(x, y);
                    if (open)
                    {
                        // Closure also has dark lettering on light cards. Gold changes red
                        // and green, but the local blue contrast still outlines those strokes.
                        bool dark = darkLetters && (color & 255) < 70 &&
                            x >= band.Left + step && x + step < band.Right &&
                            (pixels.Color(x - step, y) & 255) >= 100 && (pixels.Color(x + step, y) & 255) >= 100;
                        int ink = dark ? 2 : NameInk(color);
                        if (previous == null) colors[i++] = ink;
                        else
                        {
                            int prior = previous[i++];
                            if (prior != 0) oldInk++;
                            if (ink != 0) newInk++;
                            if (prior == 2 && ink == 2) stableCore++;
                            if ((prior == 0) != (ink == 0))
                            {
                                flips++;
                                if (prior + ink == 1) faintFlips++;
                            }
                        }
                        continue;
                    }
                    // A folded shop keeps the strict RGB probe for immediate reopening.
                    if (previous == null)
                    {
                        colors[i++] = color;
                        continue;
                    }
                    int old = previous[i++];
                    if (color == old) continue;
                    int delta = Math.Abs((color >> 16) - (old >> 16)) +
                        Math.Abs((color >> 8 & 255) - (old >> 8 & 255)) + Math.Abs((color & 255) - (old & 255));
                    difference += delta;
                    if (delta >= 96) changed += delta >= 240 ? 2 : 1;
                    if (changed >= 6) return null;
                }
            // Each slot and the collapse button have independent noise budgets.
            // A short name can have more shimmering grey edge pixels than white strokes.
            // Discount only faint changes when the solid strokes still match.
            if (bandIndex < bands.Length - 1 && stableCore >= 12)
                flips -= Math.Min(12, faintFlips);
            if (open && flips > Math.Max(8, Math.Max(oldInk, newInk) / 5)) return null;
        }
        return open || difference <= colors.Length * 15 ? colors : null;
    }

    private static int NameInk(int color)
    {
        int r = color >> 16, g = color >> 8 & 255, b = color & 255;
        int low = Math.Min(r, Math.Min(g, b)), high = Math.Max(r, Math.Max(g, b));
        // White and dim grey lettering, plus the blue tint of frozen offers.
        if (low >= 175 && high - low <= 48 || r >= 108 && g - r >= 25 && b - r >= 38) return 2;
        return low >= 125 && high - low <= 24 ? 1 : 0;
    }

    public Task<IReadOnlyList<ShopItem>> ReadAsync(
        byte[] screenshot, int width, int height, IReadOnlyList<string> trackedNames)
    {
        if (trackedNames.Count == 0)
        {
            ClearRead();
            return Task.FromResult<IReadOnlyList<ShopItem>>([]);
        }
        var pixels = BmpPixels.TryRead(ImageBytes.ToBmp(screenshot))!;
        long tick = Environment.TickCount64;
        return TryReuse(pixels, tick, trackedNames) is { } cached ? Task.FromResult(cached) :
            ReadFreshAsync(pixels, trackedNames, tick);
    }

    private void ClearRead()
    {
        _sample = null;
        IsShopOpen = false;
        Upgrade = null;
        _cardSlots = [];
        DiagnosticText = "";
    }

    // Compare to the last OCR-confirmed label, never to a moving average.
    internal sealed class ShopButton(ShopLayout layout, Rectangle box, BmpPixels source)
    {
        internal ShopLayout Layout { get; } = layout;
        internal Rectangle Box { get; } = box;
        private readonly byte[] _gray = Sample(source, box);

        private static byte[] Sample(BmpPixels pixels, Rectangle area)
        {
            var gray = new byte[area.Width * area.Height];
            int i = 0;
            for (int y = area.Top; y < area.Bottom; y++)
                for (int x = area.Left; x < area.Right; x++)
                    gray[i++] = (byte)pixels.Gray(x, y);
            return gray;
        }

        internal bool Matches(BmpPixels pixels, bool cropped = false)
        {
            if (!cropped && (pixels.Width != Layout.Width || pixels.Height != Layout.Height)) return false;
            var area = cropped ? new Rectangle(0, 0, pixels.Width, pixels.Height) : Box;
            int changed = 0, error = 0, i = 0;
            double a = 0, b = 0, aa = 0, bb = 0, ab = 0;
            for (int y = 0; y < Box.Height; y++)
            {
                int py = area.Top + (2 * y + 1) * area.Height / (2 * Box.Height);
                for (int x = 0; x < Box.Width; x++)
                {
                    int px = area.Left + (2 * x + 1) * area.Width / (2 * Box.Width);
                    int u = _gray[i++], v = pixels.Gray(px, py);
                    int delta = Math.Abs(v - u);
                    error += delta;
                    if (delta > 12) changed++;
                    if (cropped)
                    {
                        a += u; b += v; aa += u * u; bb += v * v; ab += u * v;
                    }
                }
            }
            int n = _gray.Length;
            if (error <= n * 8 && changed <= n / 20) return true;
            // The desktop renderer may resample an emulator or a wide client. A correlated
            // glyph can defer removal until the normal scan, but cannot establish an open shop.
            if (!cropped) return false;
            double av = aa * n - a * a, bv = bb * n - b * b;
            return av > 36d * n * n && bv > 36d * n * n && ab * n - a * b > .60 * Math.Sqrt(av * bv);
        }
    }

    internal async Task<ShopLayout?> LocateAsync(BmpPixels pixels, int count)
    {
        ClearRead();
        int w = pixels.Width, h = pixels.Height;
        var theme = Theme;
        if (_lockedLayout is { } locked && (locked.Width != w || locked.Height != h ||
            locked.Theme != theme || !locked.Fits(count))) _lockedLayout = null;
        if (_openButton == null || _openButton.Layout.Theme != theme || !_openButton.Matches(pixels))
        {
            _openButton = null;
            // Without a button anchor, any pixel in the search area can signal an opening.
            var probe = ControlProbe(w, h);
            var digest = pixels.RegionDigest(probe.Left, probe.Top, probe.Right, probe.Bottom);
            if (_closedShop is { } closed && closed.Width == w && closed.Height == h &&
                closed.Theme == theme && closed.Digest.AsSpan().SequenceEqual(digest)) return null;
            _closedShop = null;
            using var stream = new MemoryStream(pixels.EncodedFrame);
            using var source = new Bitmap(stream);
            if (await ProbeControlAsync(source) == null)
            {
                _closedShop = (w, h, theme, digest);
                return null;
            }
        }
        IsShopOpen = true;
        if (count is < 4 or > 6) return null;
        var layout = _lockedLayout;
        if (layout == null)
        {
            var (lefts, pitch) = DetectSlots(pixels, w);
            if (lefts.Count > 0 && (w - lefts[^1]) / pitch is >= 1.8 and <= 2.3)
            {
                var measured = new ShopLayout(w, h, theme, lefts[^1], pitch);
                if (measured.Fits(count))
                {
                    layout = measured;
                    if (lefts.Count >= 4 && (w - lefts[^1]) / pitch is >= 1.92 and <= 2.18)
                        _lockedLayout = layout;
                }
            }
            if (layout == null)
            {
                // The collapse label sits 1.58 pitches to the right of slot zero's left edge.
                // Keep probing the edges on subsequent frames; an estimate must never become a lock.
                pitch = ShopLayout.StandardPitch(w, h);
                double center = (_controlRegion.X + _controlRegion.Width / 2) * w;
                int left = (int)Math.Round(Math.Clamp(center - 1.58 * pitch, w - 2.3 * pitch, w - 1.8 * pitch));
                layout = new(w, h, theme, left, pitch) { Estimated = true };
            }
        }
        if (_openButton == null || _openButton.Layout != layout)
        {
            var box = Rectangle.Intersect(new(0, 0, w, h), Rectangle.FromLTRB(
                (int)(_controlRegion.X * w), (int)(_controlRegion.Y * h),
                (int)Math.Ceiling((_controlRegion.X + _controlRegion.Width) * w),
                (int)Math.Ceiling((_controlRegion.Y + _controlRegion.Height) * h)));
            if (box.Width > 0 && box.Height > 0) _openButton = new(layout, box, pixels);
        }
        _cardSlots = Enumerable.Range(0, count).Reverse().Select(layout.Slot).ToArray();
        return layout;
    }

    private static Rectangle ControlProbe(int width, int height) =>
        Rectangle.FromLTRB((int)(width * .65), height * 3 / 4, width, height);

    private async Task<OcrTextResult?> ProbeControlAsync(Bitmap source)
    {
        int width = source.Width, height = source.Height;
        var box = ControlProbe(width, height);
        int probeWidth = box.Width, probeHeight = box.Height;
        double scale = Math.Min(900d / probeWidth, 1080d / height);
        using var probe = new Bitmap(Math.Max(1, (int)Math.Round(probeWidth * scale)),
            Math.Max(1, (int)Math.Round(probeHeight * scale)));
        using (var g = Graphics.FromImage(probe))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(source, new Rectangle(Point.Empty, probe.Size), box, GraphicsUnit.Pixel);
        }
        var controls = await engine.RecognizeRegionAsync(ImageBytes.Encode(probe), 0, 0, probe.Width, probe.Height);
        var hit = controls.FirstOrDefault(t => t.Text.Contains("收起", StringComparison.Ordinal));
        DiagnosticText = $"右下角探测 {probe.Width}x{probe.Height}：" + string.Join("; ", controls.Select(t => t.Text));
        if (hit == null) return null;
        _controlRegion = ((box.Left + hit.Box.X * (double)probeWidth / probe.Width) / width,
            (box.Top + hit.Box.Y * (double)probeHeight / probe.Height) / height,
            hit.Box.W * (double)probeWidth / probe.Width / width,
            hit.Box.H * (double)probeHeight / probe.Height / height);
        return hit;
    }

    internal async Task<IReadOnlyList<ShopItem>> ReadFreshAsync(
        BmpPixels pixels, IReadOnlyList<string> trackedNames, long tick)
    {
        ClearRead();
        if (trackedNames.Count == 0) return [];
        var theme = Theme;
        IReadOnlyList<ShopItem> Remember(IReadOnlyList<ShopItem> cards)
        {
            if (!IsShopOpen || cards.Count > 0)
            {
                var bands = SampleBands(pixels.Width, pixels.Height, cards);
                _sample = new(pixels.Width, pixels.Height, theme, trackedNames.ToArray(), tick,
                    bands, SampleShop(pixels, bands)!, cards);
            }
            return cards;
        }
        using var stream = new MemoryStream(pixels.EncodedFrame);
        using var source = new Bitmap(stream);
        _openButton = null;
        _closedShop = null;
        var hit = await ProbeControlAsync(source);
        if (hit == null) return Remember([]);
        int width = pixels.Width, height = pixels.Height;
        if (_lockedLayout is { } locked && (locked.Width != width || locked.Height != height || locked.Theme != theme))
            _lockedLayout = null;
        // Work in the original 2x name coordinates, enlarging only the control-anchored name band.
        int frameHeight = height;
        height = Math.Max(1080, height);
        width = (int)Math.Round(width * (double)height / frameHeight);
        int canvasTop = Math.Max(height * 3 / 4, (int)Math.Floor((_controlRegion.Y - _controlRegion.Height) * height));
        int canvasBottom = Math.Min(height, (int)Math.Ceiling((_controlRegion.Y + 2.6 * _controlRegion.Height) * height));
        var control = new OcrTextResult(hit.Text, ((int)Math.Round(_controlRegion.X * width * 2),
            (int)Math.Round((_controlRegion.Y * height - canvasTop) * 2),
            (int)Math.Round(_controlRegion.Width * width * 2), (int)Math.Round(_controlRegion.Height * height * 2)));
        using var strip = new Bitmap(width * 2, (canvasBottom - canvasTop) * 2, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(strip))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(source, new Rectangle(Point.Empty, strip.Size), 0f, canvasTop * (float)frameHeight / height,
                source.Width, (canvasBottom - canvasTop) * (float)frameHeight / height, GraphicsUnit.Pixel);
        }

        var (cardLefts, pitch) = DetectSlots(pixels, width);

        var encoded = ImageBytes.Encode(strip);
        // BMP ROIs are copied to tightly packed native BGR buffers by TrySetRecognitionImage.
        // Cut at card boundaries where possible; overlapping tiles also cover unaligned layouts.
        async Task<List<OcrTextResult>> ReadSegments(byte[] band, int y, int h)
        {
            List<OcrTextResult> results = [];
            int end = Math.Min(strip.Width, control.Box.X + control.Box.W);
            for (int x = 0; x < end;)
            {
                int right = Math.Min(x + 1280, end);
                int next = right;
                if (right < end)
                {
                    int edge = cardLefts.LastOrDefault(left => left * 2 > x + 480 && left * 2 <= right);
                    if (edge > 0) next = right = edge * 2;
                    else next -= 320;
                }
                var segment = await engine.RecognizeRegionAsync(band, x, y, right - x, h);
                foreach (var text in segment)
                {
                    if (results.Any(t => t.Text == text.Text && Math.Min(t.Box.X + t.Box.W, text.Box.X + text.Box.W)
                        - Math.Max(t.Box.X, text.Box.X) > Math.Min(t.Box.W, text.Box.W) / 2)) continue;
                    results.Add(text);
                }
                x = next;
            }
            return results;
        }
        var texts = await ReadSegments(encoded, 0, strip.Height);
        // The upgrade button and right panel span an extra 0.38 and 1.14 pitches.
        // Correct a missing outside border only when the measured edges agree.
        var upgrade = texts.FirstOrDefault(t => t.Text is "升级" or "已满级" && t.Box.X < width);
        if (upgrade != null && cardLefts.Count >= 3)
        {
            double center = (upgrade.Box.X + upgrade.Box.W / 2d) / 2;
            int count = (int)Math.Round((width - center) / pitch - 1.52);
            double measured = (width - center) / (count + 1.52);
            double first = center + .38 * measured;
            if (count is >= 3 and <= 6 && Math.Abs(measured - pitch) < pitch * .07 &&
                cardLefts.All(x => Math.Abs((x - first) / measured - Math.Round((x - first) / measured)) < .16))
            {
                pitch = measured;
                cardLefts = Enumerable.Range(0, count).Select(i => (int)Math.Round(first + pitch * i)).ToList();
                Upgrade = new((int)Math.Round(center * pixels.Width / width), pitch * pixels.Width / width, upgrade.Text == "已满级");
            }
        }
        _cardSlots = cardLefts.Select(left => (left / (double)width, pitch / width)).ToArray();
        DiagnosticText += "\n分段名称带：" + string.Join("; ", texts.Select(t => $"{t.Text} @ {t.Box}"));

        // Refresh and collapse share the space to the right of the cards. OCR can merge
        // a card name and the button label, so locate the label within its text box.
        string controlText = control.Text.Replace(" ", "");
        double limit = (control.Box.X + control.Box.W * controlText.IndexOf("收起", StringComparison.Ordinal)
            / (double)controlText.Length - height * .25) / 2;
        bool IsMerchandise(ShopItem item)
        {
            double center = (item.OcrRegion.X + item.OcrRegion.Width / 2) * width;
            return center < limit && (cardLefts.Count == 0 ||
                center >= cardLefts[0] - pitch * .1 && center < cardLefts[^1] + pitch * 1.1);
        }

        // Anchor the name line to eligible text, or to the adjacent control
        // when freezing has hidden every catalogue name from the first pass.
        var items = MatchNames(texts.Where(t => Math.Abs(t.Box.Y + t.Box.H / 2.0
            - control.Box.Y - control.Box.H / 2.0) < control.Box.H * 1.5).ToList(),
            width, height, canvasTop, _names).Where(IsMerchandise).ToList();
        var centers = items.Select(i => (i.OcrRegion.Y * height - canvasTop
            + i.OcrRegion.Height * height / 2) * 2).Order().ToArray();
        var heights = items.Select(i => i.OcrRegion.Height * height * 2).Order().ToArray();
        double nameCenter = centers.Length == 0 ? control.Box.Y + control.Box.H * 1.1 : centers[centers.Length / 2];
        double textHeight = heights.Length == 0 ? control.Box.H * .8 : heights[heights.Length / 2];
        bool IsOnNameRow(ShopItem item) => Math.Abs((item.OcrRegion.Y * height - canvasTop
            + item.OcrRegion.Height * height / 2) * 2 - nameCenter) <= textHeight * .65;
        items.RemoveAll(item => !IsOnNameRow(item));
        int nameTop = Math.Max(0, (int)(nameCenter - textHeight * .65));
        int nameHeight = Math.Min(strip.Height - nameTop, (int)Math.Ceiling(textHeight * 1.3));

        bool complete = cardLefts.Count > 0;
        int covered = 0;
        foreach (var left in cardLefts)
        {
            int count = items.Count(i => (i.OcrRegion.X + i.OcrRegion.Width / 2) * width >= left
                && (i.OcrRegion.X + i.OcrRegion.Width / 2) * width < left + pitch);
            covered += count;
            if (count > 1 || count == 0 && !ShopPurchaseDetector.IsEmpty(pixels,
                SlotLocation((left / (double)width, pitch / width))))
            {
                complete = false;
                break;
            }
        }
        if (complete && covered == items.Count)
        {
            IsShopOpen = true;
            return Remember(FinishItems(items, trackedNames));
        }
        IsShopOpen = true;
        if (items.Count == 0 && cardLefts.Count > 0 && theme != GameShopTheme.Closure)
        {
            // Frozen names can all disappear. Their band still has a fixed
            // position inside the detected card, scaled by its actual pitch.
            nameTop = (int)Math.Round((height - canvasTop) * 2
                - pitch * (theme == GameShopTheme.Terminal ? .56 : .673));
            nameHeight = (int)Math.Round(pitch * (theme == GameShopTheme.Terminal ? .236 : .273));
            nameCenter = nameTop + nameHeight / 2.0;
            textHeight = nameHeight;
        }
        nameTop = Math.Clamp(nameTop, 0, strip.Height - 1);
        nameHeight = Math.Clamp(nameHeight, 1, strip.Height - nameTop);
        var recovered = await ReadSegments(encoded, nameTop, nameHeight);
        DiagnosticText += "\n增强识别：" + string.Join("; ", recovered.Select(t => $"{t.Text} @ {t.Box}"));
        foreach (var item in MatchNames(recovered, width, height, canvasTop, _names).Where(i => IsOnNameRow(i) && IsMerchandise(i)))
        {
            // The two OCR passes can leave a few pixels between boxes for the same label.
            if (items.Any(i => i.Name == item.Name
                && Math.Max(i.OcrRegion.X, item.OcrRegion.X)
                    < Math.Min(i.OcrRegion.X + i.OcrRegion.Width, item.OcrRegion.X + item.OcrRegion.Width)
                        + height * .005 / width))
                continue;
            items.Add(item);
        }
        if (cardLefts.Count > 0)
        {
            for (int slot = 0; slot < cardLefts.Count; slot++)
            {
                int left = cardLefts[slot];
                if (items.Any(i => (i.OcrRegion.X + i.OcrRegion.Width / 2) * width >= left
                    && (i.OcrRegion.X + i.OcrRegion.Width / 2) * width < left + pitch))
                    continue;
                if (ShopPurchaseDetector.IsEmpty(pixels, SlotLocation(_cardSlots[slot]))) continue;
                // Keep contrast local to this label. A sweep on a neighbour or
                // the snowflake below a frozen name must not set its black point.
                var bounds = new Rectangle((int)((left + pitch * .16) * 2), nameTop,
                    (int)(pitch * 1.55), nameHeight);
                bounds.Intersect(new Rectangle(Point.Empty, strip.Size));
                if (bounds.Width <= 0 || bounds.Height <= 0) continue;
                using var patch = NamePatch(strip, bounds, theme);
                var enhanced = await engine.RecognizeLineAsync(ImageBytes.Encode(patch), 0, 0, patch.Width, patch.Height);
                var local = MatchNames(enhanced.Select(t => t with { Box = (bounds.X, bounds.Y, bounds.Width, bounds.Height) })
                    .ToList(), width, height, canvasTop, _names);
                if (local.Count == 1 && IsMerchandise(local[0]))
                {
                    items.Add(local[0]);
                    continue;
                }
                if (theme == GameShopTheme.Closure) continue;
                foreach (double fraction in new[] { .82, .50 })
                {
                    int lineLeft = (int)Math.Round((left + pitch * .14) * 2);
                    int lineWidth = (int)Math.Round(pitch * fraction * 2);
                    var lines = await engine.RecognizeLineAsync(encoded, lineLeft,
                        nameTop, lineWidth, nameHeight);
                    DiagnosticText += $"\n单行区域 {lineLeft},{nameTop},{lineWidth},{nameHeight}：" + string.Join("; ", lines.Select(t => t.Text));
                    var matches = MatchNames(lines.Select(t => new OcrTextResult(
                        t.Text.Replace("斯卡菜", "斯卡蒂").Replace("复泰", "复奏"),
                        (lineLeft, nameTop, lineWidth, nameHeight))).ToList(), width, height, canvasTop, _names)
                        .Where(i => IsOnNameRow(i) && IsMerchandise(i)).ToList();
                    if (matches.Count != 1) continue;
                    items.AddRange(matches);
                    break;
                }
            }
        }
        var result = FinishItems(items, trackedNames);
        // A missed name on an occupied slot needs another chance on the next scan.
        return UnnamedSlotsAreEmpty(pixels, items) ? Remember(result) : result;
    }

    private static Bitmap NamePatch(Bitmap strip, Rectangle bounds, GameShopTheme theme)
    {
        var samples = new List<int>();
        for (int y = bounds.Top; y < bounds.Bottom; y += 3)
            for (int x = bounds.Left; x < bounds.Right; x += 4)
            {
                var c = strip.GetPixel(x, y);
                samples.Add((c.R + 2 * c.G + c.B) / 4);
            }
        samples.Sort();
        int low = samples[samples.Count / 20], high = samples[samples.Count * 19 / 20];
        // Ice washes out blue and green first. Retain the red channel fallback
        // for low-contrast lettering in the two light-on-dark skins.
        bool frozen = high - low < 45 && theme != GameShopTheme.Closure;
        float gain = Math.Min(6, 255f / Math.Max(1, high - low));
        float red = frozen ? 5 : gain / 4, green = frozen ? 0 : gain / 2, blue = frozen ? 0 : gain / 4;
        float offset = frozen ? (theme == GameShopTheme.Terminal ? -1.3f : -1.72f) : -low * gain / 255;
        using var attributes = new ImageAttributes();
        attributes.SetColorMatrix(new ColorMatrix([
            [red, red, red, 0, 0], [green, green, green, 0, 0], [blue, blue, blue, 0, 0],
            [0, 0, 0, 1, 0], [offset, offset, offset, 0, 1]]));
        var patch = new Bitmap(bounds.Width, bounds.Height);
        try
        {
            using var graphics = Graphics.FromImage(patch);
            graphics.DrawImage(strip, new Rectangle(Point.Empty, patch.Size), bounds.X, bounds.Y,
                bounds.Width, bounds.Height, GraphicsUnit.Pixel, attributes);
            return patch;
        }
        catch
        {
            patch.Dispose();
            throw;
        }
    }

    internal static (List<int> Lefts, double Pitch) DetectSlots(BmpPixels pixels, int width)
    {
        var measured = MeasureSlots(pixels, width, continuous: false);
        if (measured.Lefts.Count > 0 && (width - measured.Lefts[^1]) / measured.Pitch is >= 1.8 and <= 2.3)
            return measured;
        // Dark seams can be weaker than portrait strokes. Require consistent polarity over most of the band.
        var seams = MeasureSlots(pixels, width, continuous: true);
        return seams.Lefts.Count > 0 && (width - seams.Lefts[^1]) / seams.Pitch is >= 1.8 and <= 2.3
            ? seams : measured;
    }

    private static (List<int> Lefts, double Pitch) MeasureSlots(BmpPixels pixels, int width, bool continuous)
    {
        // Repeated vertical card edges provide the pitch at the current UI size.
        // Portrait details vary by row; a card border persists across most rows.
        var edges = new List<double>();
        int edgeStart = -1, edgeLast = -1;
        int edgeTop = (int)(pixels.Height * .77), edgeBottom = (int)(pixels.Height * .87);
        // A sixth card can start at 12.1% of the viewport, left of the five-card scan band.
        for (int x = Math.Max(1, (int)(pixels.Width * .08)); x < pixels.Width * .90; x++)
        {
            int votes = 0, falling = 0;
            for (int y = edgeTop; y < edgeBottom; y++)
            {
                int a = pixels.Color(x - 1, y), b = pixels.Color(x, y);
                int r = (a >> 16) - (b >> 16), g = (a >> 8 & 255) - (b >> 8 & 255), blue = (a & 255) - (b & 255);
                if (!continuous)
                {
                    if (Math.Abs(r) + Math.Abs(g) + Math.Abs(blue) > 70) votes++;
                }
                else if (r + g + blue > 30) votes++;
                else if (r + g + blue < -30) falling++;
            }
            if (Math.Max(votes, falling) <= (edgeBottom - edgeTop) * (continuous ? .75 : .40))
                continue;
            if (edgeStart >= 0 && x - edgeLast > pixels.Height * .014)
            {
                edges.Add((edgeStart + edgeLast) / 2.0);
                edgeStart = -1;
            }
            if (edgeStart < 0) edgeStart = x;
            edgeLast = x;
        }
        if (edgeStart >= 0) edges.Add((edgeStart + edgeLast) / 2.0);
        // Exclude portrait strokes that are closer than even the smallest
        // UI scale. The vertical reference is the client area, not any padding.
        double scaleHeight = Math.Min(pixels.Height, pixels.Width * 9d / 16);
        var pitches = edges.Zip(edges.Skip(1), (a, b) => b - a)
            .Where(gap => gap > scaleHeight * .18 && gap < scaleHeight * .25).Order().ToArray();
        var cardLefts = new List<int>();
        double pitch = 0;
        if (pitches.Length >= 2)
        {
            pitch = pitches[pitches.Length / 2];
            var aligned = edges.Select(anchor => edges.Where(edge => Math.Abs((edge - anchor) / pitch
                - Math.Round((edge - anchor) / pitch)) < .08).ToArray()).OrderByDescending(row => row.Length).First();
            if (aligned.Length == 3 && (pixels.Width - aligned[^1]) / pitch is >= 1.8 and <= 2.3 &&
                Math.Abs((aligned[^1] - aligned[0]) / pitch - 2) < .08)
            {
                // Four offers can expose only the three interior seams, ending at slot zero.
                pitch = (aligned[^1] - aligned[0]) / 2;
                for (int i = 3; i >= 0; i--)
                    cardLefts.Add((int)Math.Round((aligned[^1] - i * pitch) * width / pixels.Width));
            }
            else if (aligned.Length >= 4)
            {
                int count = (int)Math.Round((aligned[^1] - aligned[0]) / pitch);
                // The upgrade panel may hide one side of the leftmost seam.
                bool interior = continuous && aligned.Length == count + 1 && count >= 4;
                pitch = interior ? (aligned[^2] - aligned[1]) / (count - 2) : (aligned[^1] - aligned[0]) / count;
                double first = interior ? aligned[^2] - pitch * (count - 1) : aligned[0];
                for (int i = 0; i < count; i++)
                    cardLefts.Add((int)Math.Round((first + i * pitch) * width / pixels.Width));
            }
            if (pitch <= scaleHeight * .18 || pitch >= scaleHeight * .25) return ([], 0);
            pitch *= width / (double)pixels.Width;
        }
        return (cardLefts, pitch);
    }

    // Locate every changed slot against a recently named shelf. A changed occupied
    // portrait, a moving shop control or an ambiguous layout requires fresh OCR.
    internal IReadOnlyList<ShopItem>? CompareOpenShelf(BmpPixels previous, BmpPixels current, IReadOnlyList<ShopItem> cards)
    {
        if (!IsShopOpen || previous.Width != current.Width || previous.Height != current.Height || cards.Count < 3)
            return null;
        int w = current.Width, h = current.Height;
        if (_cardSlots.Length < cards.Count) return null;

        // The control label must still be present in the same place.
        if (_controlRegion.Width <= 0 || !Similar((int)(_controlRegion.X * w), (int)(_controlRegion.Y * h),
            (int)(_controlRegion.Width * w), (int)(_controlRegion.Height * h), 2, .94)) return null;
        var remaining = new List<ShopItem>(cards.Count);
        foreach (var card in cards)
        {
            if (card is not ShopOffer { Slot.Width: > 0 } offer) return null;
            var slot = offer.Slot;
            if (ShopPurchaseDetector.IsEmpty(current, card))
            {
                if (ShopPurchaseDetector.IsEmpty(previous, card)) return null;
                continue;
            }
            int pitch = (int)Math.Round(slot.Width * w);
            if (!Similar((int)((slot.Left + .18 * slot.Width) * w), h - (int)(pitch * 1.10),
                (int)(pitch * .58), (int)(pitch * .45), 4, .96) &&
                !SameGlyphs(previous, current, card.OcrRegion, card.OcrRegion.Height * h)) return null;
            remaining.Add(card);
        }
        return remaining.Count > 0 && UnnamedSlotsAreEmpty(current, remaining) ? remaining : null;

        bool Similar(int left, int top, int width, int height, int step, double minimum)
        {
            double a = 0, b = 0, aa = 0, bb = 0, ab = 0;
            int n = 0;
            for (int y = top; y < Math.Min(h, top + height); y += step)
                for (int x = left; x < Math.Min(w, left + width); x += step)
                {
                    int u = previous.Gray(x,y), v = current.Gray(x,y);
                    a += u; b += v; aa += u*u; bb += v*v; ab += u*v; n++;
                }
            double av = aa*n - a*a, bv = bb*n - b*b;
            return av > 36d*n*n && bv > 36d*n*n && ab*n - a*b >= minimum*Math.Sqrt(av*bv);
        }
    }

    private bool UnnamedSlotsAreEmpty(BmpPixels frame, IReadOnlyList<ShopItem> cards)
    {
        foreach (var slot in _cardSlots)
        {
            if (cards.Any(c => c.OcrRegion.X + c.OcrRegion.Width / 2 >= slot.Left &&
                c.OcrRegion.X + c.OcrRegion.Width / 2 < slot.Left + slot.Width)) continue;
            var location = SlotLocation(slot);
            if (!ShopPurchaseDetector.IsEmpty(frame, location)) return false;
        }
        return true;
    }

    // Compare glyphs locally so a dimmed price state can keep its name, while a
    // replaced character or an appended suffix invalidates that slot.
    internal async Task<bool> VerifyNamedShelfAsync(BmpPixels original, BmpPixels current, IReadOnlyList<ShopItem> remaining)
    {
        if (original.Width != current.Width || original.Height != current.Height || remaining.Count == 0) return false;
        using var stream = new MemoryStream(current.EncodedFrame);
        using var bitmap = new Bitmap(stream);
        if (!UnnamedSlotsAreEmpty(current, remaining) || !await Verify(_controlRegion, "收起", true)) return false;
        foreach (var card in remaining)
            if (!await Verify(card.OcrRegion, card.Name, false)) return false;
        return true;

        async Task<bool> Verify((double X, double Y, double Width, double Height) region, string name, bool control)
        {
            var padding = control ? 0 : region.Height * current.Height;
            if (SameGlyphs(original, current, region, padding)) return true;
            var bounds = Rectangle.Intersect(new Rectangle(0, 0, current.Width, current.Height),
                Rectangle.FromLTRB((int)(region.X * current.Width) - 2, (int)(region.Y * current.Height) - 2,
                    (int)Math.Ceiling((region.X + region.Width) * current.Width + padding) + 2,
                    (int)Math.Ceiling((region.Y + region.Height) * current.Height) + 2));
            var texts = await ReadPatchLineAsync(bitmap, bounds, !control);
            if (control) return texts.Any(t => t.Text.Contains("收起", StringComparison.Ordinal));
            var matches = MatchNames(texts, bounds.Width * 2, bounds.Height * 2, 0, _names);
            return matches.Count == 1 && matches[0].Name == name;
        }
    }

    private static bool SameGlyphs(BmpPixels original, BmpPixels current,
        (double X, double Y, double Width, double Height) region, double padding)
    {
        int left = Math.Max(0, (int)(region.X * current.Width - padding));
        int right = Math.Min(current.Width, (int)Math.Ceiling((region.X + region.Width) * current.Width + padding));
        int top = Math.Max(0, (int)(region.Y * current.Height) - 1);
        int bottom = Math.Min(current.Height, (int)Math.Ceiling((region.Y + region.Height) * current.Height) + 1);
        int block = Math.Max(4, (bottom - top) / 3);
        bool hasInk = false;
        for (int y = top; y < bottom; y += block)
            for (int x = left; x < right; x += block)
            {
                int n = 0, a = 0, b = 0, aa = 0, bb = 0, ab = 0, maxDelta = 0;
                for (int j = y; j < Math.Min(y + block, bottom); j++)
                    for (int i = x; i < Math.Min(x + block, right); i++)
                    {
                        int u = original.Gray(i,j), v = current.Gray(i,j);
                        a += u; b += v; aa += u*u; bb += v*v; ab += u*v; n++;
                        maxDelta = Math.Max(maxDelta, Math.Abs(u-v));
                    }
                double av = (double)aa*n - (double)a*a, bv = (double)bb*n - (double)b*b;
                hasInk |= av > 100d*n*n;
                if (maxDelta <= 18 || av < 16d*n*n && bv < 16d*n*n) continue;
                if (av <= 0 || bv <= 0 || (double)ab*n - (double)a*b < .96*Math.Sqrt(av*bv)) return false;
            }
        return hasInk;
    }

    internal async Task<int> ReadOfferPriceAsync(byte[] frame, ShopItem card, double pitchRatio)
    {
        var (width, height) = ImageBytes.GetDimensions(frame);
        double pitch = width * pitchRatio;
        var offer = card as ShopOffer;
        bool measured = offer is { Slot.Width: > 0 };
        int x = (int)Math.Round(measured ? offer!.Slot.Left * width + pitch * ((offer.Theme ?? Theme) == GameShopTheme.Terminal ? .44 : .66)
            : card.OcrRegion.X * width + pitch * .44);
        int y = (int)Math.Round(measured ? height - pitch * 1.22 : card.OcrRegion.Y * height - pitch * .88);
        int size = (int)Math.Round(pitch * .12);
        if (size < 1 || x < 0 || y < 0 || x + size > width || y + size > height) return 0;
        var line = await engine.RecognizeLineAsync(frame, x, y, size, size);
        return line.Count == 1 && int.TryParse(line[0].Text.Trim(), out int price) && price > 0 ? price : 0;
    }

    internal ShopOffer SlotLocation((double Left, double Width) slot) =>
        new() { Slot = slot, Theme = Upgrade != null ? Theme : null, OcrRegion = (slot.Left + slot.Width * .18, 0, 0, 0) };

    private IReadOnlyList<ShopItem> FinishItems(List<ShopItem> items, IReadOnlyList<string> trackedNames)
    {
        var occurrences = new Dictionary<string, int>();
        items.Sort((a, b) => a.OcrRegion.X.CompareTo(b.OcrRegion.X));
        foreach (var item in items)
        {
            if (item is ShopOffer offer)
            {
                double center = item.OcrRegion.X + item.OcrRegion.Width / 2;
                if (_lockedLayout is { } layout)
                {
                    int index = (int)Math.Ceiling((layout.RightmostLeft - center * layout.Width) / layout.Pitch);
                    if (index is >= 0 and < 6 && layout.Slot(index).Left >= 0) offer.Slot = layout.Slot(index);
                }
                if (offer.Slot.Width == 0)
                    offer.Slot = _cardSlots.FirstOrDefault(s => center >= s.Left && center < s.Left + s.Width);
                if (Upgrade != null) offer.Theme = Theme;
            }
            occurrences.TryGetValue(item.Name, out int occurrence);
            item.Id = $"{item.Name}@{occurrence}";
            occurrences[item.Name] = occurrence + 1;
        }
        return items.Where(i => trackedNames.Contains(i.Name)).ToList();
    }

    /// <summary>Verify a candidate on a new frame without recognizing the whole shop again.</summary>
    public async Task<bool> IsSameOpenShopAsync(byte[] before, byte[] after, IReadOnlyList<ShopItem> remaining)
    {
        // A refresh can momentarily empty the whole shop; require a surviving named card.
        if (!IsShopOpen || remaining.Count == 0) return false;
        using var beforeStream = new MemoryStream(before);
        using var previous = new Bitmap(beforeStream);
        using var afterStream = new MemoryStream(after);
        using var current = new Bitmap(afterStream);
        if (previous.Size != current.Size) return false;
        if (_cardSlots.Length > 0 && !UnnamedSlotsAreEmpty(BmpPixels.TryRead(ImageBytes.ToBmp(after))!, remaining)) return false;
        var changed = new List<ShopItem>();
        foreach (var card in remaining)
        {
            // Include the next glyph: a refresh may replace a name with a longer name sharing its prefix.
            int padding = (int)Math.Ceiling(card.OcrRegion.Height * current.Height);
            int left = Math.Max(0, (int)(card.OcrRegion.X * current.Width) - padding);
            int top = Math.Max(0, (int)(card.OcrRegion.Y * current.Height) - 2);
            int right = Math.Min(current.Width, (int)Math.Ceiling((card.OcrRegion.X + card.OcrRegion.Width) * current.Width) + padding);
            int bottom = Math.Min(current.Height, (int)Math.Ceiling((card.OcrRegion.Y + card.OcrRegion.Height) * current.Height) + 2);
            bool same = true;
            for (int y = top; y < bottom && same; y++)
                for (int x = left; x < right; x++)
                    if (previous.GetPixel(x, y) != current.GetPixel(x, y)) { same = false; break; }
            if (!same) changed.Add(card);
        }
        if (changed.Count > 0 && _cardSlots.Length == 0) return false;
        var bounds = Rectangle.FromLTRB((int)(_controlRegion.X * current.Width), (int)(_controlRegion.Y * current.Height),
            (int)Math.Ceiling((_controlRegion.X + _controlRegion.Width) * current.Width),
            (int)Math.Ceiling((_controlRegion.Y + _controlRegion.Height) * current.Height));
        var control = await ReadPatchLineAsync(current, bounds, false);
        if (!control.Any(t => t.Text.Contains("收起", StringComparison.Ordinal))) return false;
        foreach (var card in changed)
        {
            if (card is not ShopOffer { Slot.Width: > 0 } offer) return false;
            var slot = offer.Slot;
            var nameBounds = Rectangle.FromLTRB(Math.Max((int)((slot.Left + slot.Width * .1) * current.Width),
                    (int)(card.OcrRegion.X * current.Width) - 3),
                Math.Max(0, (int)(card.OcrRegion.Y * current.Height) - 3),
                Math.Min(current.Width, (int)Math.Ceiling((slot.Left + slot.Width * .96) * current.Width)),
                Math.Min(current.Height, (int)Math.Ceiling((card.OcrRegion.Y + card.OcrRegion.Height) * current.Height) + 3));
            var texts = await ReadPatchLineAsync(current, nameBounds, true);
            var names = MatchNames(texts, nameBounds.Width * 2, nameBounds.Height * 2, 0, _names);
            if (names.Count != 1 || names[0].Name != card.Name) return false;
        }
        return true;
    }

    private async Task<IReadOnlyList<OcrTextResult>> ReadPatchLineAsync(Bitmap frame, Rectangle bounds, bool name)
    {
        using var patch = new Bitmap(bounds.Width * 2, bounds.Height * 2);
        using (var graphics = Graphics.FromImage(patch))
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            if (name && Theme != GameShopTheme.Closure)
            {
                using var attributes = new ImageAttributes();
                float offset = Theme == GameShopTheme.Terminal ? -1.3f : -1.72f;
                attributes.SetColorMatrix(new ColorMatrix([
                    [5, 5, 5, 0, 0], [0, 0, 0, 0, 0], [0, 0, 0, 0, 0],
                    [0, 0, 0, 1, 0], [offset, offset, offset, 0, 1]]));
                graphics.DrawImage(frame, new Rectangle(0, 0, patch.Width, patch.Height), bounds.X, bounds.Y, bounds.Width, bounds.Height, GraphicsUnit.Pixel, attributes);
            }
            else graphics.DrawImage(frame, new Rectangle(0, 0, patch.Width, patch.Height), bounds, GraphicsUnit.Pixel);
        }
        return await engine.RecognizeLineAsync(ImageBytes.Encode(patch), 0, 0, patch.Width, patch.Height);
    }

    public IReadOnlyList<ShopItem> Match(IReadOnlyList<OcrTextResult> texts,
        int width, int height, int stripTop, IReadOnlyList<string> trackedNames)
    {
        // Do not leave markers on menus/closed shops with unrelated bottom text.
        if (!texts.Any(t => t.Text.Contains("收起", StringComparison.Ordinal) && t.Box.X + t.Box.W > width * 1.6))
            return [];
        return MatchNames(texts, width, height, stripTop, trackedNames);
    }

    private IReadOnlyList<ShopItem> MatchNames(IReadOnlyList<OcrTextResult> texts,
        int width, int height, int stripTop, IReadOnlyList<string> trackedNames)
    {
        var items = new List<ShopItem>();
        var occurrences = new Dictionary<string, int>();
        foreach (var text in texts.OrderBy(t => t.Box.X))
        {
            var value = text.Text.Replace(" ", "").Replace("傑", "杰").Replace("奧", "奥")
                .Replace("卫成推荐信", "卫戍推荐信").Replace("野繫", "野鬃")
                .Replace("卫成推荐值", "卫戍推荐信")
                .Replace("野紫", "野鬃").Replace("云边", "云迹");
            // Resolve against the whole catalogue before filtering tracking. Otherwise
            // tracking 维式重锤 would also match an untracked 终极维式重锤.
            var matches = new List<(string Name, int Start, int Length)>();
            foreach (var name in _names)
            {
                var candidate = name.Replace(" ", "");
                int start = value.IndexOf(candidate, StringComparison.Ordinal);
                while (start >= 0)
                {
                    if ((candidate.Length > 1 || value.Trim('M', 'X', 'A', '△', '入', 'λ', '×') == candidate)
                        && !matches.Any(m => start < m.Start + m.Length && start + candidate.Length > m.Start))
                        matches.Add((name, start, candidate.Length));
                    start = value.IndexOf(candidate, start + candidate.Length, StringComparison.Ordinal);
                }
            }

            // Wide images can merge neighbouring labels (or 鸿雪 + 收起). Split
            // their OCR bounds by character span instead of discarding a slot.
            foreach (var match in matches.OrderBy(m => m.Start))
            {
                if (!trackedNames.Contains(match.Name))
                    continue;
                // The shopkeeper panel can resemble a one-character operator
                // (e.g. "山"); only accept names within the merchandise area.
                if (text.Box.X + text.Box.W * (match.Start + match.Length / 2.0) / value.Length
                    > width + height * 1440 / 1080.0)
                    continue;
                // Overlapping OCR tiles may spell the same glyph differently
                // before catalogue normalization. Keep adjacent duplicates distinct.
                double x = (text.Box.X + text.Box.W * match.Start / (double)value.Length) / (2 * width);
                double w = text.Box.W * match.Length / (double)value.Length / (2 * width);
                if (items.Any(i => i.Name == match.Name &&
                    Math.Min(i.OcrRegion.X + i.OcrRegion.Width, x + w) - Math.Max(i.OcrRegion.X, x) > .5 * Math.Min(w, i.OcrRegion.Width)))
                    continue;
                occurrences.TryGetValue(match.Name, out int occurrence);
                occurrences[match.Name] = occurrence + 1;
                items.Add(new ShopOffer
                {
                    Id = $"{match.Name}@{occurrence}",
                    Name = match.Name,
                    OcrRegion = (x, (stripTop + text.Box.Y / 2.0) / height, w, text.Box.H / (2.0 * height)),
                });
            }
        }
        return items;
    }
}
