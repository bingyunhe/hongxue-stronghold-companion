using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services.PassiveCapture;

internal enum SnapshotAction { Keep, Takeover, Close }
internal enum LocateAction { Takeover, Close, Fallback, Discard }
internal enum CloseProbeAction { Keep, Close }
internal enum VisualPublishAction { Discard, ClearPassiveAndPublish, Stabilize }

internal static class PassiveShopPolicy
{
    internal static readonly RecognitionDecision ThemeChange =
        new(DisplaySource.None, FrameEvidence.LocateAnchor, TriggerMode.EventWake, "theme-changed");

    internal readonly record struct SnapshotResult(SnapshotAction Action, ShopLayout? Layout = null,
        List<ShopItem>? Items = null, bool ShouldWake = false);

    internal readonly record struct LocateResult(LocateAction Action, ShopLayout? Layout = null,
        List<ShopItem>? Items = null, RecognitionDecision? ShopDecision = null, bool ClearExisting = false,
        bool ThemeChanged = false, bool Rewake = false);

    internal static SnapshotResult OnPassiveSnapshot(in DualSourceFusion before, in DualSourceFusion next,
        ShopLayout? currentLayout, bool pausedOrBanActive, GameShopTheme currentTheme, RecognitionDecision shop)
    {
        if (next.View == ViewOwnership.Spectating || next.Round?.Phase is not (null or 3 or 102) ||
            before.Round?.Phase is 3 or 102 && next.Round?.Phase is not (3 or 102))
            return new(SnapshotAction.Close);

        bool newMatch = before.MatchGeneration != next.MatchGeneration;
        if (currentLayout != null && !pausedOrBanActive && shop.Needs(FrameEvidence.LocateAnchor) &&
            !newMatch && before.Round?.Round == next.Round?.Round && currentLayout.Theme == currentTheme &&
            currentLayout.Fits(next.ShopSize))
        {
            if (before.Diy == next.Diy && before.Economy!.Slots.AsSpan().SequenceEqual(next.Economy!.Slots.AsSpan()))
                return new(SnapshotAction.Keep);
            return next.ShopItems(currentLayout) is { } items
                ? new(SnapshotAction.Takeover, currentLayout, items)
                : new(SnapshotAction.Close);
        }

        bool wake = !pausedOrBanActive && shop.TriggerMode == TriggerMode.EventWake &&
            (newMatch || before.Round != next.Round || before.ShopSize != next.ShopSize ||
             before.ShopFailure() != null || !before.Economy!.Slots.AsSpan().SequenceEqual(next.Economy!.Slots.AsSpan()));
        return new(currentLayout == null ? SnapshotAction.Keep : SnapshotAction.Close, ShouldWake: wake);
    }

    internal static LocateResult OnLocateCompleted(in DualSourceFusion observed, in RecognitionArbitration currentArbitration,
        ShopLayout? locatedLayout, ShopLayout? currentLayout, GameShopTheme observedTheme, GameShopTheme currentTheme,
        bool lifecycleValid, bool canWatchShop)
    {
        bool clear = currentLayout != null;
        if (!lifecycleValid || !currentArbitration.Enabled || currentArbitration.RunEnded)
            return new(LocateAction.Discard, ClearExisting: clear);
        if (observedTheme != currentTheme || locatedLayout != null && locatedLayout.Theme != observedTheme)
            return new(LocateAction.Discard, ClearExisting: clear, ThemeChanged: true, Rewake: canWatchShop);

        // If the theme changed before this frame, the new anchor can already be valid.
        bool replacedTheme = currentLayout != null && currentLayout.Theme != observedTheme;
        var current = currentArbitration.Source;
        if (!currentArbitration.Spectating && current.View == ViewOwnership.Unknown)
            return new(LocateAction.Fallback, ClearExisting: clear, ThemeChanged: replacedTheme);
        if (currentArbitration.Spectating || current.MatchGeneration != observed.MatchGeneration ||
            current.Round?.Phase is not (3 or 102) || current.Round.Round != observed.Round?.Round)
            return new(LocateAction.Discard, ClearExisting: clear, ThemeChanged: replacedTheme);

        var shop = currentArbitration.ShopFor(locatedLayout);
        // An absent anchor closes the shelf immediately, even if the economy degraded during location.
        if (locatedLayout == null)
            return new(LocateAction.Close, Items: [], ShopDecision: shop, ClearExisting: clear, ThemeChanged: replacedTheme);
        if (!shop.Needs(FrameEvidence.LocateAnchor) || current.ShopItems(locatedLayout) is not { } items)
            return new(LocateAction.Fallback, ShopDecision: shop, ClearExisting: clear, ThemeChanged: replacedTheme);
        return new(LocateAction.Takeover, locatedLayout, items, shop, ThemeChanged: replacedTheme);
    }

    internal static bool CanProbeClose(bool canWatchShop, bool capturing, bool scanning, bool manual,
        ShopLayout? currentLayout, ShopLayout? buttonLayout) =>
        canWatchShop && !capturing && !scanning && !manual && currentLayout != null && currentLayout == buttonLayout;

    internal static CloseProbeAction OnCloseProbe(bool canWatchShop, bool scanning, bool manual,
        ShopLayout? currentLayout, ShopLayout buttonLayout, bool lifecycleValid, bool sameButton, bool? visible) =>
        visible == false && lifecycleValid && sameButton &&
        CanProbeClose(canWatchShop, false, scanning, manual, currentLayout, buttonLayout)
            ? CloseProbeAction.Close : CloseProbeAction.Keep;

    internal static VisualPublishAction OnVisualPublish(in RecognitionArbitration view, int? run, int currentRun,
        ShopLayout? currentLayout)
    {
        if (!view.Enabled || view.RunEnded || run != null && run != currentRun ||
            view.Source.Round?.Phase is not (null or 3 or 102)) return VisualPublishAction.Discard;
        return currentLayout != null ? VisualPublishAction.ClearPassiveAndPublish : VisualPublishAction.Stabilize;
    }
}
