// Added for ASP Assistant Arknights on 2026-11-13; see NOTICE.
// The reading regions follow StrongholdAssistant's EconomyReader (LBEILC/StrongholdAssistant, Apache-2.0).
using System.Text.RegularExpressions;
using System.Text;
using System.Drawing;

namespace HongxueCompanion.Core.Services;

/// <summary>
/// What the shop phase shows besides the cards: round, funds, the upgrade price and the mode name.
/// Any part that was not readable is null.
/// </summary>
public sealed record ShopEconomy(int? Round, int? Money, int? UpgradeCost, bool UpgradeMaxed, string? Mode, bool IsPreparation)
{
    public bool HasAny => Round is not null || Money is not null || UpgradeCost is not null || UpgradeMaxed;
}

/// <summary>
/// Reads the shop HUD from the same frame as the shop cards.
/// <list type="bullet">
/// <item>Top bar: 「回合 N」 left of the phase title (休息一下 / 休整 during preparation); the mode name
/// (规程等级 N / …模拟) sits at the top left.</item>
/// <item>Bottom: the upgrade card's price badge above 升级, and the funds badge at the right edge on the same row.</item>
/// </list>
/// The bottom HUD is anchored to the bottom edge and grows with the in-game UI size (90–100), so its scale is
/// measured from where 升级 sits instead of assumed from the frame height.
/// </summary>
public sealed class ShopEconomyReader(IOcrEngine ocr)
{
    private double _hudScale;
    private (int Center, int Width, int Height, double Scale, byte[] Pixels, int Cost)? _upgradeBadge;
    private (BmpPixels Pixels, Rectangle ModeBox, Rectangle PhaseBox, Rectangle RoundBox, int Round, string Mode)? _purchaseHeader;
    private (BmpPixels Pixels, Rectangle Region, int Round, string Mode, int Value, long ReadAt)? _verifiedWallet;
    internal Func<long> WalletTick { get; init; } = () => Environment.TickCount64;
    private const int WalletLifetimeMs = 8000;
    internal int WalletRemainingMs => _verifiedWallet is { } saved
        ? (int)Math.Max(0, WalletLifetimeMs - (WalletTick() - saved.ReadAt)) : 0;
    // 1080p at UI size 90: 升级 text top is 101 px above the bottom edge; badges are 38 px tall, 273 px up.
    private const double ButtonFromBottom = 101;
    private const double BadgeFromBottom = 273;
    private const double BadgeHeight = 38;

    private static readonly Regex RoundInline = new(@"回合[^\d?？]{0,2}(\d{1,2})$", RegexOptions.Compiled);
    private static readonly Regex ModeName = new(@"^[^\p{L}\p{N}]*(规程等级\d{1,2}|入门协议|[一-龥]{2}模拟)$", RegexOptions.Compiled);

    public Task<ShopEconomy> ReadAsync(byte[] png, int width, int height) => ReadAsync(png, width, height, false);

    internal async Task<ShopEconomy> ReadAsync(byte[] png, int width, int height, bool reuseIdleFunds, ShopUpgrade? upgrade = null)
    {
        // Direct PNG reads need the same pixels as live scans for both the header and the wallet.
        if (png is [0x89, (byte)'P', ..]) png = ImageBytes.ToBmp(png);
        double s = Math.Min(width / 1920.0, height / 1080.0);
        var (round, mode, preparation, _, _) = await ReadTopAsync(png, width, height, s);

        int? buttonCenter = upgrade?.Center;
        bool maxed = upgrade?.Maxed == true;
        double k;
        if (upgrade is { } anchor)
            k = Math.Abs(anchor.Pitch - 218.5 * s) < 3 * s ? s : anchor.Pitch / 218.5;
        else
        {
            var bottom = await ocr.RecognizeRegionAsync(png, 0, (int)(height - 160 * s * 1.15), (int)(width * 0.6), (int)(160 * s * 1.15));
            var button = bottom.FirstOrDefault(t => t.Text.Contains("满级", StringComparison.Ordinal))
                         ?? bottom.FirstOrDefault(t => t.Text.Contains("升级", StringComparison.Ordinal))
                         ?? await ProbeButtonAsync(png, width, height, s);
            double ratio = button is null ? 1 : (height - button.Box.Y) / (ButtonFromBottom * s);
            k = s * (ratio < 1.04 ? 1 : Math.Min(ratio, 10.0 / 9));
            if (button != null) buttonCenter = button.Box.X + button.Box.W / 2;
            maxed = button?.Text.Contains("满级", StringComparison.Ordinal) == true;
        }
        _hudScale = k;
        int? cost = null;
        if (buttonCenter is int center && !maxed)
        {
            // The upgrade price has a separate cache covering all five OCR crops.
            var badge = BmpPixels.TryRead(png)?.RegionDigest(
                center - (int)Math.Ceiling(32 * k), height - (int)Math.Ceiling((BadgeFromBottom + 4) * k),
                center + (int)Math.Ceiling(38 * k), height - (int)Math.Floor((BadgeFromBottom - BadgeHeight - 4) * k));
            if (badge != null && _upgradeBadge is { } last && last.Center == center && last.Scale == k
                && last.Width == width && last.Height == height && badge.AsSpan().SequenceEqual(last.Pixels))
                cost = last.Cost;
            else
            {
                cost = await ReadBadgeAsync(png, center - (int)(26 * k), height, k, (int)(52 * k));
                if (badge != null && cost is int price) _upgradeBadge = (center, width, height, k, badge, price);
            }
        }
        // A non-shop badge cannot validate a wallet from the previous preparation.
        if (!preparation && upgrade == null) _verifiedWallet = null;
        var money = preparation || upgrade != null ? await ReadWalletAsync(png, width, height, round, mode, reuseIdleFunds)
            : await ReadBadgeAsync(png, width - (int)(120 * k), height, k, (int)(48 * k));
        return new(round, money, cost, maxed, mode, preparation);
    }

    // The gold funds badge can be located independently of the upgrade label, whose
    // animated OCR box sometimes puts the funds crop below the top of the digit.
    // Capture sampling and the HUD reader may share one immutable BMP. Cache only
    // its measured rectangle, never the balance or a strong reference to the frame.
    private sealed record WalletAnchor(WeakReference<byte[]> Image, Rectangle Digits);
    private volatile WalletAnchor? _walletAnchor;

    private Rectangle MoneyDigits(BmpPixels pixels)
    {
        if (_walletAnchor is { } last && last.Image.TryGetTarget(out var frame) && frame == pixels.EncodedFrame)
            return last.Digits;
        var digits = LocateMoneyDigits(pixels);
        _walletAnchor = new(new(pixels.EncodedFrame), digits);
        return digits;
    }

    private static Rectangle LocateMoneyDigits(BmpPixels pixels)
    {
        double scale = Math.Min(pixels.Width / 1920d, pixels.Height / 1080d);
        int left = pixels.Width - (int)(245 * scale), right = pixels.Width - (int)(25 * scale);
        var edges = new List<(int X, int End, int Y)>();
        var mergedTop = Rectangle.Empty;
        for (int y = pixels.Height - (int)(315 * scale); y < pixels.Height - (int)(205 * scale); y++)
        {
            int start = left;
            for (int x = left; x <= right; x++)
            {
                int color = pixels.Color(x, y);
                int red = color >> 16, green = color >> 8 & 255, blue = color & 255;
                if (red > 130 && green > 82 && red - blue > 68 && green - blue > 45) continue;
                int span = x - start, end = x - 1;
                if (span >= 65 * scale && span <= 140 * scale)
                {
                    int coveringY = -1;
                    foreach (var edge in edges)
                    {
                        int height = y - edge.Y;
                        if (height < 29 * scale || height > 50 * scale) continue;
                        if (edge.End - edge.X + 1 <= 140 * scale &&
                            Math.Abs(edge.X - start) < 8 * scale && Math.Abs(edge.End - end) < 8 * scale)
                            return Digits(edge.X, edge.End, edge.Y);
                        if (edge.X <= start && edge.End >= end) coveringY = edge.Y;
                    }
                    // A gold background can extend the upper border. Use its innermost row
                    // and the lower edge's width only if there are strokes between them.
                    if (mergedTop.IsEmpty && coveringY >= 0)
                    {
                        var digits = Digits(start, end, coveringY);
                        if (HasContrastingStrokes(pixels, digits)) mergedTop = digits;
                    }

                    Rectangle Digits(int x0, int x1, int top) => Rectangle.FromLTRB(x0 + (int)Math.Round(span * .42),
                        top + (int)Math.Round((y - top) * .07), x1 + 1, y - (int)Math.Round((y - top) * .04));
                }
                if (span >= 65 * scale) edges.Add((start, end, y));
                start = x + 1;
            }
        }
        return mergedTop;
    }

    private (int Width, int Height, System.Drawing.Rectangle Rect) _sampleBadge;

    internal byte[] SampleMoneyPixels(BmpPixels frame)
    {
        var rect = MoneyDigits(frame);
        var last = _sampleBadge;
        if (last.Width == frame.Width && last.Height == frame.Height && (rect.IsEmpty ||
            Math.Abs(last.Rect.X - rect.X) <= 4 && Math.Abs(last.Rect.Y - rect.Y) <= 2))
            rect = last.Rect;
        if (rect.IsEmpty) return [];
        _sampleBadge = (frame.Width, frame.Height, rect);
        var sample = new byte[24 * 12];
        for (int row = 0; row < 12; row++)
            for (int col = 0; col < 24; col++)
                sample[row * 24 + col] = (byte)frame.Gray(rect.X + (2 * col + 1) * rect.Width / 48,
                    rect.Y + (2 * row + 1) * rect.Height / 24);
        return sample;
    }

    private (int, int) _lastMoneySize;
    private System.Drawing.Rectangle _lastMoneyDigits;

    /// <summary>Rechecks only funds while the same shop layout remains open.</summary>
    public Task<int?> ReadMoneyAsync(byte[] png, int width, int height) =>
        ReadMoneyAsync(png, width, height, BmpPixels.TryRead(png), null);

    // Only for a newly named shelf when normal crops failed. Remove the moving
    // background and enlarge the gold digits inside the measured wallet.
    internal async Task<int?> ReadRefreshMoneyAsync(BmpPixels pixels)
    {
        var box = MoneyDigits(pixels);
        if (box.IsEmpty && _lastMoneySize == (pixels.Width, pixels.Height)) box = _lastMoneyDigits;
        if (box.IsEmpty) return null;
        using var digits = new Bitmap(box.Width, box.Height);
        int top = box.Height, bottom = 0;
        for (int y = 0; y < box.Height; y++)
            for (int x = 0; x < box.Width; x++)
            {
                var rgb = pixels.Color(box.X + x, box.Y + y);
                int r = rgb >> 16, g = (rgb >> 8) & 255, b = rgb & 255;
                if (r < 145 || g < 95 || r - b < 90 || g - b < 55) continue;
                top = Math.Min(top, y);
                bottom = y;
                digits.SetPixel(x, y, Color.White);
            }
        if (bottom - top < box.Height * .4) return null;
        using var enlarged = new Bitmap(box.Width * 3, box.Height * 3);
        using (var graphics = Graphics.FromImage(enlarged))
        {
            graphics.Clear(Color.Black);
            graphics.DrawImage(digits, 0, 0, enlarged.Width, enlarged.Height);
        }
        return Number(await ocr.RecognizeLineAsync(ImageBytes.Encode(enlarged), 0, 0, enlarged.Width, enlarged.Height));
    }

    private async Task<int?> ReadMoneyAsync(byte[] png, int width, int height, BmpPixels? pixels, Rectangle? anchoredDigits)
    {
        if (pixels is not null)
        {
            var digits = anchoredDigits ?? MoneyDigits(pixels);
            if (digits.IsEmpty && _lastMoneySize == (width, height)) digits = _lastMoneyDigits;
            if (!digits.IsEmpty)
            {
                _lastMoneySize = (width, height);
                _lastMoneyDigits = digits;
                int left = digits.Right, right = digits.Left, top = digits.Bottom, bottom = digits.Top;
                for (int row = digits.Top; row < digits.Bottom; row++)
                    for (int col = digits.Left; col < digits.Right; col++)
                    {
                        int color = pixels.Color(col,row), red = color >> 16, green = (color >> 8) & 255, blue = color & 255;
                        if (red < 145 || green < 95 || red-blue < 90 || green-blue < 55) continue;
                        left = Math.Min(left,col); right = Math.Max(right,col);
                        top = Math.Min(top,row); bottom = Math.Max(bottom,row);
                    }
                if (bottom-top >= digits.Height * .4)
                {
                    int pad = (bottom-top+1)/2;
                    var ink = System.Drawing.Rectangle.Intersect(digits, System.Drawing.Rectangle.FromLTRB(left-pad,
                        top-pad/3, right+pad+1, bottom+pad/3+1));
                    if (Number(await ocr.RecognizeLineAsync(png, ink.X, ink.Y, ink.Width, ink.Height)) is int value)
                        return value;
                }
                if (Number(await ocr.RecognizeLineAsync(png, digits.X, digits.Y, digits.Width, digits.Height)) is int balance)
                    return balance;
            }
        }
        double scale = _hudScale;
        int x = width - (int)(120 * scale), w = (int)(48 * scale);
        // Leave room for the left stroke of 0 and the leading 1 of 15 at UI 90 in 16:10.
        int y = height - (int)((BadgeFromBottom - 1) * scale);
        var inner = await ocr.RecognizeLineAsync(png, x-(int)(7*scale), y, w+(int)(7*scale), (int)((BadgeHeight - 6) * scale));
        return Number(inner) ?? await ReadBadgeAsync(png, x, height, scale, w);
    }

    private static int? ValidRound(int? number) => number is >= 1 and <= 25 ? number : null;

    internal async Task<ShopEconomy> ReadPreparationAsync(byte[] png, int width, int height) =>
        (await ReadPreparationEvidenceAsync(png, width, height)).Hud;

    internal async Task<(ShopEconomy Hud, Rectangle RoundBox, Rectangle PhaseBox)> ReadPreparationEvidenceAsync(byte[] png, int width, int height)
    {
        double scale = Math.Min(width / 1920d, height / 1080d);
        var (round, mode, preparation, roundBox, phaseBox) = await ReadTopAsync(png, width, height, scale);
        return (new(round, null, null, false, mode, preparation), roundBox, phaseBox);
    }

    /// <summary>Fresh round, preparation phase and funds for a pending purchase; reuse the measured HUD scale.</summary>
    public async Task<ShopEconomy> ReadPurchaseAsync(byte[] png, int width, int height, ShopEconomy previous)
    {
        (int? Round, string? Mode, bool Preparation) header = default;
        if (_purchaseHeader is { } anchor && anchor.Mode == previous.Mode && BmpPixels.TryRead(png) is { } pixels &&
            pixels.Width == anchor.Pixels.Width && pixels.Height == anchor.Pixels.Height)
        {
            // Re-read just the label whose ink changed. Falling back to the whole HUD
            // still covers a new layout or a label that disappeared.
            var verifiedMode = SameInk(pixels, anchor.Pixels, anchor.ModeBox, wallet: false) ? anchor.Mode
                : (await ReadLabel(anchor.ModeBox)).Select(word => ModeName.Match(word.Text.Trim()))
                    .FirstOrDefault(match => match.Success)?.Groups[1].Value;
            if (verifiedMode == anchor.Mode && (SameInk(pixels, anchor.Pixels, anchor.PhaseBox, wallet: false) ||
                (await ReadLabel(anchor.PhaseBox)).Any(IsPreparation)))
            {
                var box = anchor.RoundBox;
                if (SameRegion(pixels, anchor.Pixels, box)) header = (anchor.Round, anchor.Mode, true);
                else
                {
                    var line = await ReadLabel(box);
                    string text = string.Concat(line.Select(word => word.Text)).Trim();
                    var roundLabel = RoundInline.Match(text);
                    int? current = HiddenRound(text, png, box) ? 15 :
                        roundLabel.Success ? int.Parse(roundLabel.Groups[1].Value) : Number(line);
                    if (ValidRound(current) is int turn) header = (turn, anchor.Mode, true);
                }
            }
        }
        if (!header.Preparation)
        {
            var full = await ReadPreparationAsync(png, width, height);
            header = (full.Round, full.Mode, full.IsPreparation);
        }
        var (round, mode, preparation) = header;
        var money = preparation && round == previous.Round && mode == previous.Mode
            ? await ReadWalletAsync(png, width, height, round, mode, false) : null;
        return previous with { Round = round, Mode = mode, IsPreparation = preparation, Money = money };

        Task<IReadOnlyList<OcrTextResult>> ReadLabel(Rectangle box) =>
            ocr.RecognizeLineAsync(png, box.X, box.Y, box.Width, box.Height);
    }

    internal async Task<int?> ReadActionRoundAsync(byte[] frame, Rectangle box)
    {
        var words = await ocr.RecognizeLineAsync(frame, box.X, box.Y, box.Width, box.Height);
        var text = string.Concat(words.Select(word => word.Text)).Trim().Normalize(NormalizationForm.FormKC);
        if (HiddenRound(text, frame, box)) return 15;
        if (text.StartsWith("回合", StringComparison.Ordinal)) text = text[2..].Trim();
        return int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
            out var round) ? ValidRound(round) : null;
    }

    internal async Task<bool?> ReadActionPhaseAsync(byte[] frame, Rectangle box)
    {
        var words = await ocr.RecognizeLineAsync(frame, box.X, box.Y, box.Width, box.Height);
        if (words.Any(IsPreparation)) return true;
        var text = string.Concat(words.Select(word => word.Text)).Normalize(NormalizationForm.FormKC);
        return IsBattleCounter(text) || text.Contains("作战") || text.Contains("战斗") ? false : null;
    }

    private static bool IsBattleCounter(string text) => Regex.IsMatch(text, @"^\s*[0-9]+\s*/\s*[0-9]+\s*$");

    internal async Task<bool> HasBattleCounterAsync(byte[] frame, Rectangle box)
    {
        var words = await ocr.RecognizeLineAsync(frame, box.X, box.Y, box.Width, box.Height);
        return IsBattleCounter(string.Concat(words.Select(word => word.Text)).Normalize(NormalizationForm.FormKC));
    }

    internal void ResetPurchaseCache() => (_purchaseHeader, _verifiedWallet) = (null, null);

    internal bool HasPurchaseHeader(int width, int height, string mode) =>
        _purchaseHeader is { } anchor && anchor.Mode == mode && anchor.Pixels.Width == width && anchor.Pixels.Height == height;

    internal bool WalletPixelsChanged(BmpPixels current) => _verifiedWallet is { } saved &&
        !SameInk(current, saved.Pixels, saved.Region, wallet: true);

    internal async Task<int?> ReadWalletAsync(byte[] png, int width, int height, int? round, string? mode, bool reuseIdleFunds)
    {
        if (BmpPixels.TryRead(png) is not { } pixels || round is not int turn || mode is null)
        {
            _verifiedWallet = null;
            return await ReadMoneyAsync(png, width, height);
        }
        var region = MoneyDigits(pixels);
        var now = WalletTick();
        if (reuseIdleFunds && _verifiedWallet is { } saved && saved.Round == turn && saved.Mode == mode &&
            saved.Region == region && now - saved.ReadAt < WalletLifetimeMs && SameInk(pixels, saved.Pixels, region, wallet: true))
            return saved.Value;
        var money = await ReadMoneyAsync(png, width, height, pixels, region);
        _verifiedWallet = !region.IsEmpty && money is int value ? (pixels, region, turn, mode, value, now) : null;
        return money;
    }

    private static bool SameRegion(BmpPixels current, BmpPixels previous, Rectangle region) =>
        current.SameRegion(previous, region.Left, region.Top, region.Right, region.Bottom);

    private static bool SameInk(BmpPixels current, BmpPixels previous, Rectangle box, bool wallet)
    {
        if (current.Width != previous.Width || current.Height != previous.Height) return false;
        if (SameRegion(current, previous, box)) return true;
        // Background animation must not dominate the comparison. A small block rejects
        // concentrated changes to one digit even when the surrounding label is unchanged.
        int total = 0, ink = 0;
        for (int y = box.Top; y < box.Bottom; y += 8)
        for (int x = box.Left; x < box.Right; x += 8)
        {
            int changed = 0;
            for (int row = y; row < Math.Min(box.Bottom, y + 8); row++)
            for (int col = x; col < Math.Min(box.Right, x + 8); col++)
            {
                bool a = HudInk(previous.Color(col, row), wallet), b = HudInk(current.Color(col, row), wallet);
                if (a) ink++;
                if (a != b) changed++;
            }
            total += changed;
            if (changed > 4 || total > (wallet ? 5 : 12)) return false;
        }
        return ink >= 12;
    }

    private static bool HudInk(int color, bool wallet)
    {
        int r = color >> 16, g = color >> 8 & 255, b = color & 255;
        return wallet ? r >= 145 && g >= 95 && r - b >= 90 && g - b >= 55
            : (77 * r + 150 * g + 29 * b) / 256 >= 175 || r > 115 && r - g > 50 && r - b > 50;
    }

    private static bool HasLabelInk(BmpPixels pixels, Rectangle box, bool allowCyan = false)
    {
        int ink = 0;
        for (int y = box.Top; y < box.Bottom; y++)
        for (int x = box.Left; x < box.Right; x++)
        {
            int color = pixels.Color(x, y);
            int r = color >> 16, g = color >> 8 & 255, b = color & 255;
            bool cyanBadge = allowCyan && g > 100 && b > 100 && Math.Min(g, b) - r > 45;
            if ((HudInk(color, wallet: false) || cyanBadge) && ++ink >= 12) return true;
        }
        return false;
    }

    /// <summary>
    /// A number inside a hexagonal badge. Single stylised digits are easy to misread (7 → 2 / Z, 0 → D / 8) and
    /// the badge outline reads as a letter when the crop touches it, so a few slightly shifted crops vote:
    /// the number at least two agree on wins, otherwise nothing is reported. A wrong price is worse than none.
    /// </summary>
    private async Task<int?> ReadBadgeAsync(byte[] png, int x, int height, double k, int w)
    {
        var votes = new List<int>();
        foreach (var (dx, dy, grow) in new[] { (0, 0, 0), (0, 3, 6), (0, -3, 0), (-3, 0, 6), (3, 0, 0) })
        {
            int y = (int)(height - (BadgeFromBottom + dy) * k);
            if (Number(await ocr.RecognizeLineAsync(png, x + (int)(dx * k), y, w + (int)(grow * k), (int)(BadgeHeight * k))) is { } n)
            {
                votes.Add(n);
                if (votes.Count(v => v == n) == 3) return n; // Three votes cannot be outvoted by the remaining two crops.
            }
        }
        var best = votes.GroupBy(v => v).OrderByDescending(g => g.Count()).FirstOrDefault();
        return best is not null && best.Count() >= 2 && best.Count() * 2 > votes.Count ? best.Key : null;
    }

    /// <summary>
    /// The greyed 升级 of some skins is missed by text detection; read the few spots the card can occupy
    /// (left of 6 / 5 / 4 / 3 shop slots, 218 px apart at UI size 90), as <see cref="TerminalLevelReader"/> does.
    /// </summary>
    private async Task<OcrTextResult?> ProbeButtonAsync(byte[] png, int width, int height, double s)
    {
        for (int slots = 6; slots >= 3; slots--)
        {
            int c = (int)Math.Round(width / 2.0 + (-685 + 218 * (6 - slots)) * s);
            int x = c - (int)(55 * s), y = height - (int)(118 * s);
            if (x < 0) continue;
            var line = await ocr.RecognizeLineAsync(png, x, y, (int)(110 * s), (int)(40 * s));
            if (line.FirstOrDefault(t => t.Text.Contains("升级", StringComparison.Ordinal) || t.Text.Contains("满级", StringComparison.Ordinal)) is { } hit)
                return hit with { Box = (x, y + (int)(17 * s), (int)(110 * s), (int)(35 * s)) };
        }
        return null;
    }

    private async Task<(int? Round, string? Mode, bool Preparation, Rectangle RoundBox, Rectangle PhaseBox)> ReadTopAsync(byte[] png, int width, int height, double s)
    {
        var top = await ocr.RecognizeRegionAsync(png, 0, 0, (int)(width * 0.6), (int)(height * 0.09));
        var modeText = top.Select(t => (Text: t, Match: ModeName.Match(t.Text.Trim()))).FirstOrDefault(t => t.Match.Success);
        string? mode = modeText.Match?.Groups[1].Value;
        var phaseText = top.FirstOrDefault(IsPreparation);
        bool preparation = phaseText is not null;
        var phaseBounds = phaseText is null ? Rectangle.Empty : Bounds(phaseText);

        int? round = null;
        bool hidden = false;
        var roundBounds = Rectangle.Empty;
        foreach (var t in top)
        {
            string text = t.Text.Trim();
            if (text.StartsWith("回合", StringComparison.Ordinal) && HiddenRound(text, png, Bounds(t)))
            {
                hidden = true;
                round = 15;
                roundBounds = Bounds(t);
                break;
            }
            if (RoundInline.Match(text) is { Success: true } m)
            {
                round = ValidRound(int.Parse(m.Groups[1].Value));
                roundBounds = Bounds(t);
                roundBounds.Width += (int)Math.Ceiling(18 * s);
            }
        }
        var label = top.FirstOrDefault(t => t.Text.Trim() == "回合");
        if (round is null && label is not null)
        {
            // The number sits in its own box to the right; read that box alone (detection often drops it).
            roundBounds = new(label.Box.X + label.Box.W + (int)(5 * s), label.Box.Y - (int)(2 * s),
                (int)(52 * s * 1.15), label.Box.H + (int)(4 * s));
            var adjacent = top.Where(t => t.Box.X >= label.Box.X + label.Box.W - 4 * s &&
                t.Box.X < label.Box.X + label.Box.W + 80 * s && Math.Abs(t.Box.Y - label.Box.Y) < 20 * s)
                .OrderBy(t => t.Box.X).FirstOrDefault(t => t != label);
            hidden = adjacent is not null && HiddenRound(adjacent.Text, png, Bounds(adjacent));
            if (hidden)
                round = 15;
            else
            {
                var line = await ocr.RecognizeLineAsync(png, roundBounds.X, roundBounds.Y, roundBounds.Width, roundBounds.Height);
                hidden = HiddenRound(string.Concat(line.Select(t => t.Text)), png, roundBounds);
                round = hidden ? 15 :
                    ValidRound(Number(line)) ?? (adjacent is null ? null : ValidRound(Number([adjacent])));
            }
        }
        if (preparation && round is null)
        {
            // The wide label can include the decoration after the digit (7 → 71).
            // Re-read the badge itself before publishing a round or caching its bounds.
            roundBounds = new(width / 2 - (int)(211 * s), (int)(33 * s), (int)(36 * s), (int)(24 * s));
            var line = await ocr.RecognizeLineAsync(png, roundBounds.X, roundBounds.Y, roundBounds.Width, roundBounds.Height);
            hidden = HiddenRound(string.Concat(line.Select(t => t.Text)), png, roundBounds);
            round = hidden ? 15 : ValidRound(Number(line));
        }
        if (!preparation && round.HasValue && mode is not null)
        {
            // During co-op the wide HUD detector can omit the text beside the skull.
            phaseBounds = PreparationPhraseBox(width, s);
            var phase = await ocr.RecognizeLineAsync(png, phaseBounds.X, phaseBounds.Y, phaseBounds.Width, phaseBounds.Height);
            preparation = phase.Any(IsPreparation);
        }
        if (preparation && round.HasValue && mode is not null && BmpPixels.TryRead(png) is { } pixels &&
            roundBounds.Width > 0 && roundBounds.Height > 0 && phaseBounds.Width > 0 && phaseBounds.Height > 0)
        {
            var modeBounds = Bounds(modeText.Text!);
            if (modeBounds.Width > 0 && modeBounds.Height > 0)
            {
                modeBounds.Width += (int)Math.Ceiling(18 * s);
                var frameBounds = new Rectangle(0, 0, width, height);
                modeBounds = Rectangle.Intersect(modeBounds, frameBounds);
                phaseBounds = Rectangle.Intersect(phaseBounds, frameBounds);
                roundBounds = Rectangle.Intersect(roundBounds, frameBounds);
                // A temporarily obscured label does not invalidate a visible anchor from
                // this capture generation. Every use still checks the current frame.
                if (HasLabelInk(pixels, modeBounds) &&
                    (HasLabelInk(pixels, phaseBounds) || hidden && HasContrastingStrokes(pixels, phaseBounds)) &&
                    (hidden || HasLabelInk(pixels, roundBounds, allowCyan: true)))
                    _purchaseHeader = (pixels, modeBounds, phaseBounds, roundBounds, round.Value, mode);
            }
        }
        return (round, mode, preparation, roundBounds, phaseBounds);
    }

    internal static Rectangle PreparationPhraseBox(int width, double scale) =>
        new(width / 2 - (int)Math.Round(27 * scale), (int)Math.Round(27 * scale),
            (int)Math.Round(122 * scale), (int)Math.Round(36 * scale));

    private static Rectangle Bounds(OcrTextResult text) => new(text.Box.X, text.Box.Y, text.Box.W, text.Box.H);
    private static bool IsPreparation(OcrTextResult text) => text.Text.Contains("休息", StringComparison.Ordinal) ||
        text.Text.Contains("休整", StringComparison.Ordinal);

    private static bool HiddenRound(string text, byte[] frame, Rectangle box)
    {
        text = text.Normalize(NormalizationForm.FormKC).Replace(" ", "");
        if (text.StartsWith("回合", StringComparison.Ordinal))
        {
            // A merged OCR box must not count the label's own strokes as badge evidence.
            text = text[2..];
            box = Rectangle.FromLTRB(box.Left + box.Width / 2, box.Top, box.Right, box.Bottom);
        }
        // OCR can mistake either hook for a 7. Never infer this round from a single hook.
        if (text is not ("??" or "?7" or "7?") ||
            (BmpPixels.TryRead(frame) ?? BmpPixels.TryRead(ImageBytes.ToBmp(frame))) is not { } pixels)
            return false;
        return HasContrastingStrokes(pixels, Rectangle.Intersect(box, new Rectangle(0, 0, pixels.Width, pixels.Height)));
    }

    private static bool HasContrastingStrokes(BmpPixels pixels, Rectangle box)
    {
        if (box.Width < 6 || box.Height < 6) return false;

        // Look for narrow strokes against both flanks, in either polarity. Require support
        // across rows and reject high-frequency noise rather than testing a theme colour.
        int radius = Math.Max(2, box.Height / 6);
        int rows = 0, jumps = 0;
        for (int y = box.Top; y < box.Bottom; y++)
        {
            bool previous = false, stroke = false;
            for (int x = box.Left + radius; x < box.Right - radius; x++)
            {
                int value = pixels.Gray(x, y);
                if (Math.Abs(value - pixels.Gray(x - 1, y)) >= 48) jumps++;
                int left = value - pixels.Gray(x - radius, y);
                int right = value - pixels.Gray(x + radius, y);
                bool contrasting = left >= 48 && right >= 48 || left <= -48 && right <= -48;
                if (contrasting && previous) stroke = true;
                previous = contrasting;
            }
            if (stroke) rows++;
        }
        return rows * 4 >= box.Height && jumps * 3 <= (box.Width - 2 * radius) * box.Height;
    }

    /// <summary>A 1–3 digit number made of the line's text; common OCR slips (O→0, l/I→1) are fixed.</summary>
    public static int? Number(IReadOnlyList<OcrTextResult> line)
    {
        var text = string.Concat(line.Select(t => t.Text)).Trim().Normalize(NormalizationForm.FormKC)
            .Replace('O', '0').Replace('o', '0').Replace('l', '1').Replace('I', '1').Replace('|', '1');
        return Regex.IsMatch(text, @"^[0-9]{1,3}$") ? int.Parse(text) : null;
    }
}
