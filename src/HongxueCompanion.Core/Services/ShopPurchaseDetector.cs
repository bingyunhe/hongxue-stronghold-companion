using System.Drawing;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

/// <summary>Confirms a purchase from a stable named card, two empty frames and a funds decrease.</summary>
public sealed class ShopPurchaseDetector
{
    private DateTimeOffset _lastOffer;
    public DateTimeOffset ConfirmedOfferAt { get; private set; }
    private List<ShopItem> _cards = [];
    private ShopEconomy? _before;
    private int _width, _height, _stable;
    private byte[]? _refreshFrame;

    internal (byte[] Frame, ShopItem Card, double Pitch)? PriceToVerify(IReadOnlyList<ShopItem> current, ShopEconomy? hud)
    {
        if (_refreshFrame is null || _shopHiddenAt.HasValue || _afterEnemyPanel || _cards.Count < 3 ||
            current.Count != _cards.Count - 1 || !SameRemainingCards(current) || hud is not { IsPreparation: true } || hud.Round != _before?.Round ||
            hud.Mode != _before?.Mode || hud.Money is not int now || _lastFundsRead is not int previous || previous <= now) return null;
        var missing = _cards.First(c => !current.Any(other => SameSlot(c, other)));
        if (missing.Price > 0) return null;
        var positions = _cards.Select(c => c.OcrRegion.X).Order().ToArray();
        double pitch = positions.Zip(positions.Skip(1), (left, right) => right - left).Min();
        return (_refreshFrame, missing, pitch);
    }
    private string _pending = "";
    private int? _pendingMoney;
    private PurchaseFrameEvidence? _emptyEvidence;
    private long? _shopHiddenAt;
    private bool _purchasePending, _afterEnemyPanel;
    private int? _confirmedFunds, _lastFundsRead;
    private int _candidateFundsReads;
    private const int CandidateFundsReadLimit = 4;
    private const int CandidateFundsWindowMs = 2000;
    private long? _candidateSince;
    private long _lastCandidateFundsRead;
    private int? _fundsBeforeCardChange;
    private long _debitTick;
    private const int DebitWindowMs = 1000;
    private string? _lastCandidateDiagnostic;
    internal bool HasStableOffer => _stable >= 2 && !NeedsConfirmation && _confirmedFunds.HasValue;
    public bool NeedsConfirmation => _emptyEvidence is not null;
    internal bool HasPendingPurchase => _purchasePending;
    internal bool NeedsFastScan(long frameTick) => _purchasePending &&
        _candidateSince is long since && frameTick - since <= CandidateFundsWindowMs;

    public bool NeedsFundsRead(IReadOnlyList<ShopItem> cards, bool shopOpen, long frameTick)
    {
        if (!shopOpen) return false;
        if (_shopHiddenAt.HasValue) return true;
        if (!SameRemainingCards(cards)) return true;
        if (cards.Count < _cards.Count)
            return _candidateSince is not long since || frameTick - since <= CandidateFundsWindowMs &&
                _candidateFundsReads < CandidateFundsReadLimit &&
                (_candidateFundsReads == 0 || frameTick - _lastCandidateFundsRead >= PurchaseFrameEvidence.MinimumSpanMs);
        return _stable == 1;
    }

    public bool CanReuseHudLayout(IReadOnlyList<ShopItem> cards, int width, int height)
        => !_shopHiddenAt.HasValue && width == _width && height == _height && SameRemainingCards(cards);

    private bool SameRemainingCards(IReadOnlyList<ShopItem> cards) => _before is not null && cards.Count <= _cards.Count
        && cards.All(c => _cards.Any(p => SameSlot(c, p) && c.Name == p.Name));

    internal void PauseForEnemyPanel()
    {
        _afterEnemyPanel = true;
        _emptyEvidence = null;
    }

    public void Reset(string reason)
    {
        if (_before is not null)
            AppLogger.Info("ShopPurchase", $"Baseline cleared: reason={reason}, stable={_stable}, money={_before.Money}, pending={_purchasePending}, cards=[{string.Join(", ", _cards.Select(c => c.Name))}]");
        _cards = [];
        _refreshFrame = null;
        _before = null;
        _afterEnemyPanel = false;
        _shopHiddenAt = null;
        _stable = 0;
        _emptyEvidence = null;
        _pending = "";
        _pendingMoney = null;
        _purchasePending = false;
        _confirmedFunds = _lastFundsRead = null;
        _candidateFundsReads = 0;
        _candidateSince = null;
        _fundsBeforeCardChange = null;
        _lastCandidateDiagnostic = null;
    }

    public IReadOnlyList<string> Observe(byte[] image, IReadOnlyList<ShopItem> cards, bool shopOpen,
        ShopEconomy? economy, IReadOnlySet<string> targets, long frameTick, bool freshFunds = true,
        DateTimeOffset? capturedAt = null, bool attemptedFunds = false)
    {
        // The purchase animation can hide the shop before either empty-slot observation.
        bool stableOffers = _stable >= 2 && !_purchasePending && _confirmedFunds.HasValue;
        if (!shopOpen && (NeedsConfirmation || stableOffers) && economy is { IsPreparation: true } && economy.Round == _before?.Round)
        {
            _shopHiddenAt ??= Environment.TickCount64;
            if (Environment.TickCount64 - _shopHiddenAt <= 3500) return [];
        }
        if (_shopHiddenAt is long hidden)
        {
            bool comparableFunds = NeedsConfirmation ? _pendingMoney == economy?.Money :
                cards.Count == _cards.Count ? _confirmedFunds == economy?.Money :
                cards.Count == _cards.Count - 1 && _confirmedFunds > economy?.Money;
            if (Environment.TickCount64 - hidden > 3500 || !freshFunds || cards.Count == 0 ||
                !SameRemainingCards(cards) || !comparableFunds)
                Reset("offers-changed-while-hidden");
            _shopHiddenAt = null;
        }
        if (!shopOpen || economy is not { IsPreparation: true, Round: not null })
        {
            Reset(!shopOpen ? "shop-closed" : economy is null ? "hud-unavailable"
                : !economy.IsPreparation ? "not-preparation" : "round-unavailable");
            return [];
        }
        if (_afterEnemyPanel)
        {
            // A paid refresh can blank every slot while the panel covers the shop.
            if (cards.Count == 0) Reset("no-visible-offer-after-enemy-panel");
            _afterEnemyPanel = false;
        }
        // A transient animation can obscure the mode label and multiple card names.
        // Keep the last verified shelf until an identifiable scene is observed again.
        if (economy.Mode is null && _before?.Mode is not null && economy.Round == _before.Round) return [];
        var (width, height) = ImageBytes.GetDimensions(image);
        bool sameScene = _before is not null && _before.Round == economy.Round && _before.Mode == economy.Mode
            && _width == width && _height == height;
        // A replacement at any position is a refresh, even when it costs the same one coin as an operator.
        bool sameCards = sameScene && SameRemainingCards(cards);
        var missing = sameCards ? _cards.Where(p => !cards.Any(c => SameSlot(c, p))).ToList() : [];
        // Selecting the first card can replace its name before the second baseline read.
        // The unchanged balance, remaining named slots and the button at that slot verify the offer.
        if (_stable == 1 && cards.Count > 0 && missing.Count == 1 && freshFunds &&
            economy.Money is int balance && _lastFundsRead == balance &&
            HasPurchaseButton(BmpPixels.TryRead(ImageBytes.ToBmp(image))!, missing[0]))
        {
            cards = _cards;
            missing.Clear();
        }
        var relevantMissing = missing.Any(c => targets.Contains(c.Name));
        if (_fundsBeforeCardChange.HasValue && !NeedsConfirmation && frameTick - _debitTick > DebitWindowMs)
        {
            _fundsBeforeCardChange = null;
            _confirmedFunds = _lastFundsRead;
            AppLogger.Info("ShopPurchase", "Payment baseline expired");
        }
        if (!sameCards || missing.Count > 0 && !relevantMissing)
        {
            _confirmedFunds = _lastFundsRead = null;
            _fundsBeforeCardChange = null;
        }
        else if (missing.Count == 0)
        {
            if (freshFunds && _stable >= 2 && _fundsBeforeCardChange is null && _confirmedFunds > economy.Money)
            {
                // The standard 500 ms scan still has two chances to see the slot clear.
                AppLogger.Info("ShopPurchase", $"Payment baseline retained: money={_confirmedFunds}->{economy.Money}, stable={_stable}");
                _fundsBeforeCardChange = _confirmedFunds;
                _debitTick = frameTick;
            }
        }
        bool firstPurchase = _refreshFrame is not null && _stable == 1 && missing.Count == 1 && cards.Count >= 2 &&
            relevantMissing && freshFunds && missing[0].Price > 0 && _lastFundsRead - economy.Money == missing[0].Price;
        var beforeMoney = firstPurchase ? _lastFundsRead : _fundsBeforeCardChange ?? _confirmedFunds;
        var empty = false;
        if (sameCards && relevantMissing)
        {
            bool due = NeedsFundsRead(cards, shopOpen, frameTick);
            _candidateSince ??= frameTick;
            if ((freshFunds || attemptedFunds) && due)
            {
                _candidateFundsReads++;
                _lastCandidateFundsRead = frameTick;
            }
        }
        if (sameCards && (_stable >= 2 || firstPurchase) && relevantMissing && beforeMoney > economy.Money)
        {
            if (BmpPixels.TryRead(ImageBytes.ToBmp(image)) is { } pixels)
                empty = missing.All(c => IsEmpty(pixels, c));
        }
        if (missing.Count > 0)
        {
            var reason = !relevantMissing ? "not-in-catalog" : _stable < 2 && !firstPurchase ? "baseline-not-stable"
                : !(beforeMoney > economy.Money) ? "funds-not-decreased" : !empty ? "slot-not-empty" : "awaiting-second-empty-frame";
            var diagnostic = $"Candidate: reason={reason}, stable={_stable}, money={beforeMoney}->{economy.Money}, round={economy.Round}, missing=[{string.Join(", ", missing.Select(c => $"{c.Name}@{c.OcrRegion.X:F3}"))}]";
            if (diagnostic != _lastCandidateDiagnostic)
            {
                AppLogger.Info("ShopPurchase", diagnostic);
                _lastCandidateDiagnostic = diagnostic;
            }
        }
        else _lastCandidateDiagnostic = null;
        if (empty)
        {
            _purchasePending = true;
            if (!freshFunds) return [];
            var pending = string.Join('|', missing.Select(c => $"{c.Name}@{c.OcrRegion.X:F3}"));
            if (_emptyEvidence is not { } first || pending != _pending || _pendingMoney != economy.Money)
            {
                _emptyEvidence = new(frameTick, image);
                _pending = pending;
                _pendingMoney = economy.Money;
                return [];
            }
            if (!first.IsFollowUp(frameTick, image)) return [];
            var purchased = missing.Where((card, index) => targets.Contains(card.Name) &&
                !missing.Take(index).Any(prior => SameSlot(prior, card))).Select(card => card.Name).ToList();
            AppLogger.Info("ShopPurchase", $"Confirmed [{string.Join(", ", purchased)}], money={beforeMoney}->{economy.Money}");
            ConfirmedOfferAt = _lastOffer;
            _lastOffer = capturedAt ?? DateTimeOffset.UtcNow;
            _refreshFrame = null;
            _stable = Math.Max(_stable, 2);
            _cards = cards.ToList();
            _before = economy;
            _confirmedFunds = _lastFundsRead = economy.Money;
            _emptyEvidence = null;
            _pending = "";
            _purchasePending = false;
            _candidateFundsReads = 0;
            _candidateSince = null;
            _fundsBeforeCardChange = null;
            _lastCandidateDiagnostic = null;
            return purchased;
        }
        if (sameCards && _stable >= 2 && relevantMissing)
        {
            // Keep the named card until empty pixels and funds agree; an animation or one bad funds
            // reading must not erase the only record of what occupied the now-empty position.
            _emptyEvidence = null;
            _pending = "";
            _purchasePending = true;
            return [];
        }
        if (!sameCards)
            AppLogger.Info("ShopPurchase", $"Baseline established: sameScene={sameScene}, round={economy.Round}, mode={economy.Mode}, size={width}x{height}, money={economy.Money}, previous=[{string.Join(", ", _cards.Select(c => c.Name))}], cards=[{string.Join(", ", cards.Select(c => $"{c.Name}@{c.OcrRegion.X:F3}"))}]");
        else if (_stable == 1 && missing.Count == 0)
            AppLogger.Info("ShopPurchase", $"Baseline stable: money={economy.Money}, cards={cards.Count}");
        _refreshFrame = !sameCards && sameScene && freshFunds && economy.Money.HasValue && cards.Count >= 3 ? image : null;
        _stable = sameCards && missing.Count == 0 ? _stable + 1 : 1;
        if (freshFunds)
        {
            if (economy.Money is { } amount && _lastFundsRead == amount) _confirmedFunds = amount;
            _lastFundsRead = economy.Money;
        }
        _lastOffer = capturedAt ?? DateTimeOffset.UtcNow;
        _cards = cards.ToList();
        _before = economy;
        _width = width; _height = height;
        _emptyEvidence = null; _pending = "";
        _purchasePending = false;
        _candidateFundsReads = 0;
        _candidateSince = null;
        return [];
    }

    internal static bool HasPurchaseButton(BmpPixels frame, ShopItem card)
    {
        int cyan = 0;
        for (int row = 0; row < 7; row++)
            for (int col = 0; col < 6; col++)
            {
                int x = (int)(card.OcrRegion.X * frame.Width + col * frame.Height * .009);
                int y = (int)((.865 + row * .014) * frame.Height);
                if (x >= frame.Width) continue;
                int rgb = frame.Color(x, y);
                int r=rgb>>16, g=(rgb>>8)&255, b=rgb&255;
                if (g>140 && b>135 && g-r>55 && b-r>55) cyan++;
            }
        return cyan >= 16;
    }

    internal static bool SameNamedSlot(ShopItem a, ShopItem b) => a.Name == b.Name && SameSlot(a, b);

    private static bool SameSlot(ShopItem a, ShopItem b)
        => Math.Abs(a.OcrRegion.Y - b.OcrRegion.Y) < (a.Name == b.Name ? .035 : .015) &&
            (Math.Abs(a.OcrRegion.X - b.OcrRegion.X) < .018 ||
             a.Name == b.Name && Math.Abs(a.OcrRegion.X - b.OcrRegion.X) < .05 &&
             Math.Min(a.OcrRegion.X + a.OcrRegion.Width, b.OcrRegion.X + b.OcrRegion.Width)
                - Math.Max(a.OcrRegion.X, b.OcrRegion.X) > .5 * Math.Min(a.OcrRegion.Width, b.OcrRegion.Width));

    // Inspect the revealed shelf at the missing card's position, independently of name OCR.
    public static bool IsEmpty(Bitmap image, ShopItem card)
        => IsEmpty(card, image.Width, image.Height, image.GetPixel);

    internal static bool IsEmpty(BmpPixels image, ShopItem card)
        => IsEmpty(card, image.Width, image.Height, (x, y) => Color.FromArgb(image.Color(x,y)));

    private static bool IsEmpty(ShopItem card, int width, int height, Func<int,int,Color> read)
    {
        var left = (int)(card.OcrRegion.X * width);
        var right = Math.Min(width - 1, left + (int)(height * .075));
        if (right <= left) return false;

        // The Ursus shelf has an eagle on beige above the red DEPARTMENT strip.
        // Its broad body narrows into separated feathers just above the name line.
        int bodyColumns = 0, featherColumns = 0, gapColumns = 0;
        for (int n = 0; n < 12; n++)
        {
            int x = left + n * (right - left) / 12;
            var footer = read(x, (int)(height * .967));
            if (footer.R * 2 <= footer.G * 3 || footer.G <= footer.B) continue;
            var beige = read(x, (int)(height * .948));
            if (beige.R < beige.G || beige.G <= beige.B || beige.G < footer.G * 1.6) continue;
            if (beige.G < read(x, (int)(height * .875)).G * 1.45) continue;
            bodyColumns++;
            if (beige.G > read(x, (int)(height * .926)).G * 1.45) featherColumns++;
            else gapColumns++;
        }
        if (bodyColumns >= 9 && featherColumns >= 2 && gapColumns >= 2) return true;

        var top = (int)(height * .84);
        int dark = 0, samples = 0;
        double strongestEdge = 0;
        for (int y = top; y < height - 1; y += Math.Max(1, height / 540))
        {
            int edge = 0, row = 0;
            for (int x = left; x < right; x += Math.Max(1, height / 540))
            {
                var color = read(x, y);
                var below = read(x, Math.Min(height - 1, y + Math.Max(1, height / 360)));
                if (color.R < 85 && color.G < 100 && color.B < 145) dark++;
                int delta = Math.Abs(color.R - below.R) + Math.Abs(color.G - below.G) + Math.Abs(color.B - below.B);
                // A dimmed card still ends in a full-width drop to the black base.
                if (delta > 90 || y >= height * .98 && delta > 30 &&
                    (below.R + below.G + below.B) * 3 < color.R + color.G + color.B) edge++;
                samples++; row++;
            }
            if (row > 0) strongestEdge = Math.Max(strongestEdge, edge / (double)row);
        }
        // Empty-slot emblems create short edges; a card border crosses most of the sampled width.
        return dark > samples * .92 && strongestEdge < .5;
    }
}
