namespace HongxueCompanion.Core.Services.PassiveCapture;

internal enum DisplaySource { None, Visual, Passive, Hybrid }
internal enum TriggerMode { Sleep, EventWake, Periodic, Manual }

[Flags]
internal enum FrameEvidence
{
    None = 0,
    LocateAnchor = 1,
    FullVisual = 2,
    VisualHud = 4,
    TerminalLevel = 8,
    RegulationLevel = 16,
    // Clicks and panel reads always require ReadPreparationAsync on the action frame,
    // even when routine funds polling is asleep.
    PreparationHud = 32,
    SearchMap = 64,
    ProjectBoard = 128,
    VisualRoster = 256,
    PassiveRoster = 512,
    EnemyPanel = 1024,
    OpeningLens = 2048,
    CustomRoster = 4096
}

internal readonly record struct RecognitionDecision(DisplaySource DisplaySource, FrameEvidence FrameEvidence,
    TriggerMode TriggerMode, string Reason)
{
    internal bool Needs(FrameEvidence evidence) => (FrameEvidence & evidence) == evidence;
}

// A projection of a single locked snapshot. Manual intent belongs to its capability only.
internal readonly record struct RecognitionArbitration(DualSourceFusion Source, bool Enabled = true,
    bool RunEnded = false, bool ManualEnemies = false, bool PreviewDismissed = false, bool ManualOpening = false,
    bool VisualSpectating = false, bool PassiveMapLocked = false, bool KnownMap = false)
{
    internal bool Spectating => VisualSpectating || Source.View == ViewOwnership.Spectating;
    private string? SleepReason => !Enabled ? "recognition-off" : RunEnded || Source.Ended ? "run-ended" :
        Source.Battle ? "battle" : null;

    internal RecognitionDecision Shop => ShopFor(null);

    internal RecognitionDecision ShopFor(ShopLayout? layout)
    {
        if (SleepReason is { } sleep) return new(DisplaySource.None, FrameEvidence.None, TriggerMode.Sleep, sleep);
        var failure = Spectating ? "spectating" : Source.ShopFailure(layout);
        return failure == null
            ? new(DisplaySource.Passive, FrameEvidence.LocateAnchor, TriggerMode.EventWake, "passive-ready")
            : new(DisplaySource.Visual, FrameEvidence.FullVisual, TriggerMode.Periodic, failure);
    }

    internal RecognitionDecision Economy
    {
        get
        {
            const FrameEvidence action = FrameEvidence.PreparationHud;
            bool funds = !Spectating && Source.HasCompleteEconomy;
            bool partial = !Spectating && (Source.Round != null || Source.Mode != null);
            var display = funds && Source.Round?.Phase != null && Source.Mode != null ? DisplaySource.Passive :
                partial ? DisplaySource.Hybrid : DisplaySource.Visual;
            if (SleepReason is { } sleep)
                return new(partial ? display : DisplaySource.None, action, TriggerMode.Sleep, sleep);
            var evidence = action;
            if (!funds) evidence |= FrameEvidence.VisualHud;
            if (Source.Level == null) evidence |= FrameEvidence.TerminalLevel;
            if (Source.Mode == null) evidence |= FrameEvidence.RegulationLevel;
            var reason = Spectating ? "spectating" : Source.View != ViewOwnership.Own ? "disconnected" :
                Source.EconomyStale ? "economy-stale" : Source.Round == null ? "round-missing" :
                Source.Economy == null ? "partial-round-only" : !funds ? "economy-loading" :
                Source.Round.Phase == null ? "phase-missing" : Source.Mode == null ? "mode-missing" : "passive-ready";
            return new(display, evidence, funds ? TriggerMode.EventWake : TriggerMode.Periodic, reason);
        }
    }

    internal RecognitionDecision Board
    {
        get
        {
            bool roster = !Source.Roster.IsDefault;
            if (SleepReason is { } sleep)
                return new(roster ? DisplaySource.Passive : DisplaySource.None, FrameEvidence.None, TriggerMode.Sleep, sleep);
            var evidence = FrameEvidence.ProjectBoard;
            if (!PassiveMapLocked && !KnownMap) evidence |= FrameEvidence.SearchMap;
            // A spectated frame can never supply ownership for the player's roster.
            if (!roster) evidence |= FrameEvidence.VisualRoster;
            else if (!Spectating) evidence |= FrameEvidence.PassiveRoster;
            var reason = Spectating ? "spectating" : Source.RosterStale ? "roster-stale" :
                PassiveMapLocked ? "map-locked" : roster ? "passive-ready" :
                Source.View == ViewOwnership.Own ? "roster-missing" : "disconnected";
            return new(!Spectating && (roster || PassiveMapLocked) ? DisplaySource.Hybrid : DisplaySource.Visual,
                evidence, TriggerMode.Periodic, reason);
        }
    }

    internal RecognitionDecision Enemies
    {
        get
        {
            const FrameEvidence panel = FrameEvidence.EnemyPanel | FrameEvidence.PreparationHud;
            bool preview = Source.Preview != null && !PreviewDismissed;
            if (ManualEnemies && !RunEnded && !Source.Battle && !Source.Ended)
                return new(DisplaySource.Visual, panel, TriggerMode.Manual, "manual-override");
            if (SleepReason is { } sleep)
                return new(preview ? DisplaySource.Passive : DisplaySource.None, FrameEvidence.None, TriggerMode.Sleep, sleep);
            if (preview) return new(DisplaySource.Passive, FrameEvidence.None, TriggerMode.EventWake, "passive-ready");
            if (Source.Preview != null) return new(DisplaySource.None, FrameEvidence.None, TriggerMode.Sleep, "preview-dismissed");
            // Enemy lists are shared. Losing personal ownership still allows a verified visual read.
            return new(DisplaySource.Visual, panel, TriggerMode.Periodic, Spectating ? "spectating" : "preview-missing");
        }
    }

    internal RecognitionDecision Opening
    {
        get
        {
            const FrameEvidence lens = FrameEvidence.OpeningLens | FrameEvidence.PreparationHud;
            if (ManualOpening) return new(DisplaySource.Visual, lens, TriggerMode.Manual, "manual-override");
            if (SleepReason is { } sleep)
                return new(Source.HasOpening ? DisplaySource.Passive : DisplaySource.None, FrameEvidence.None, TriggerMode.Sleep, sleep);
            if (!Source.Diy.IsDefault)
                return new(DisplaySource.Passive, FrameEvidence.None, TriggerMode.EventWake, "passive-ready");
            if (Source.OpeningEnemies != null)
                return new(DisplaySource.Hybrid, FrameEvidence.CustomRoster, TriggerMode.Periodic, "opening-incomplete");
            return new(DisplaySource.Visual, lens | FrameEvidence.CustomRoster, TriggerMode.Periodic, "opening-incomplete");
        }
    }
}
