using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HongxueCompanion.Core.Data;

namespace HongxueCompanion.Core.Services.PassiveCapture;

internal sealed record PlannedRoundDraft(int Round, RunEnemy[] Enemies);

internal sealed record RunTimelineDraft(DateTimeOffset Start, DateTimeOffset UpdatedAt, string Mode,
    string MapId, string Boss, string HiddenBoss, string[] Training, string[] Bans, byte BanMode,
    DiySlot[] Diy, WaveForecast[] Waves, RunRound[] Rounds, MatchEffect[] Effects, PlannedRoundDraft[]? PlannedRounds = null)
{
    internal bool Solo => CaptureContract.Modes.Any(m => m.Name == Mode &&
        (m.Key.StartsWith("mode_single_", StringComparison.Ordinal) ||
         m.Key.StartsWith("mode_training_", StringComparison.Ordinal)));

    internal bool Expired(DateTimeOffset now) =>
        now - UpdatedAt > (Solo ? TimeSpan.FromDays(7) : TimeSpan.FromMinutes(10));

    internal RunTimeline? Complete(DateTimeOffset? end) => !Rounds.Any(r => r.Locked) ? null :
        new(Guid.NewGuid(), Start, end ?? UpdatedAt, Mode, Boss, HiddenBoss, Rounds)
        {
            EndEstimated = end == null,
            Bans = [.. Bans.Select(b => PassiveBanSync.Names[b])],
            Diy = [.. Diy.OrderBy(d => d.Slot).Select(d => DiyOperators.Entries[d.Operator].Name)]
        };

    internal bool Valid()
    {
        if (Start == default || UpdatedAt < Start || Mode == null || MapId == null || Boss == null || HiddenBoss == null)
            return false;
        if (Training is not { Length: <= 3 } || Training.Any(t => !CaptureContract.Training.Any(e => t == "特训敌人·" + e.Name)) ||
            Bans == null || Bans.Any(b => b == null || !PassiveBanSync.Names.ContainsKey(b)) ||
            BanMode != byte.MaxValue && BanMode >= CaptureContract.Modes.Length) return false;
        if (Diy is not { Length: <= DiyOperators.Slots } || Diy.Any(d => d.Slot >= DiyOperators.Slots || d.Operator >= DiyOperators.Entries.Length) ||
            Diy.DistinctBy(d => d.Slot).Count() != Diy.Length) return false;
        if (Waves is not { Length: <= 15 } || Waves.Any(w => w.Round is < 1 or > 15 || w.Type == 0 || w.Type > CaptureContract.Training.Length) ||
            Waves.DistinctBy(w => w.Round).Count() != Waves.Length) return false;
        if (PlannedRounds is { } plans)
        {
            int remaining = CaptureContract.PlanLimit;
            HashSet<int> seen = [];
            foreach (var plan in plans)
            {
                if (plan?.Round is not (>= 1 and <= 15) || !seen.Add(plan.Round) ||
                    plan.Enemies is not { Length: > 0 } || plan.Enemies.Length > remaining) return false;
                remaining -= plan.Enemies.Length;
                // One name may combine several byte-sized spawn batches.
                if (plan.Enemies.Any(e => e == null || string.IsNullOrWhiteSpace(e.Name) ||
                    e.Kind is not ("常规" or "领袖" or "悬赏") ||
                    e.Count is <= 0 or > CaptureContract.PlanLimit * byte.MaxValue)) return false;
            }
        }
        if (Effects == null || Effects.Any(e => e.Index != byte.MaxValue && e.Index >= CaptureContract.EffectKeys.Length) ||
            Rounds is not { Length: <= 15 }) return false;
        for (int i = 0; i < Rounds.Length; i++)
        {
            var r = Rounds[i];
            if (r == null || r.Round != i + 1 || r.Actions == null || r.Actions.Any(a => a == null || a.Money is < -255 or > 255) ||
                r.Effects == null || r.Effects.Any(e => e == null) || r.Units == null || r.Units.Any(u => u?.Name == null) ||
                r.Enemies == null || r.Enemies.Any(e => e?.Name == null) || r.Bonds == null || r.Bonds.Any(b => b?.Name == null) ||
                r.Bonds.DistinctBy(b => b.Name).Count() != r.Bonds.Length || !LocalRunTimelineStore.ValidDetails(r)) return false;
        }
        return true;
    }
}

public sealed class LocalRunTimelineStore(string directory)
{
    internal static bool ValidDetails(RunRound row) =>
        (row.BossSide == null || row.Boss && Enum.IsDefined(row.BossSide.Value)) &&
        (row.BossDamage == null || row.BossDamage.Valid(row.Round)) &&
        row.Units.All(u => u?.Equipment != null && u.Equipment.All(CaptureContract.IsEquipment))
        && (row.Stored == null || row.Stored.All(CaptureContract.IsEquipment))
        && row.GearChanges != null && row.GearChanges.All(g => g != null && CaptureContract.IsEquipment(g.EquipId))
        && row.Escaped != null && row.Escaped.All(e => e?.Name != null && e.Count > 0);

    private readonly string path = Path.GetFullPath(Path.Combine(directory, "run-timelines.json"));
    private readonly string draftPath = Path.GetFullPath(Path.Combine(directory, "run-timeline-draft.json"));
    public bool HasLocalTimeline => File.Exists(path);
    public bool HasLocalDraft => File.Exists(draftPath);

    public RunTimeline[] Read()
    {
        RunTimeline[] result = [];
        WithMutex(path, () =>
        {
            try { result = ReadHistory(); }
            catch (InvalidDataException ex) { ProfileLayout.Quarantine(path, "Timeline", ex); }
        });
        return result;
    }

    private RunTimeline[] ReadHistory()
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var data = JsonSerializer.Deserialize<RunTimeline[]>(file);
            if (data == null || data.Any(run => run?.Rounds is not { Length: >= 1 and <= 15 } ||
                !run.Rounds.Any(r => r?.Locked == true) || run.Mode == null || run.Boss == null || run.HiddenBoss == null ||
                run.Rounds.Any(r => r?.Round is not (>= 1 and <= 15) || r.Actions == null || r.Bonds == null ||
                    r.Units == null || r.Effects == null || r.Enemies == null || r.Actions.Any(a => a == null)
                    || r.Effects.Any(e => e == null) || r.Enemies.Any(e => e?.Name == null)
                    || r.Bonds.Any(b => b?.Name == null) || r.Units.Any(u => u?.Name == null) || !ValidDetails(r))))
                throw new InvalidDataException("本地复盘数据结构无效。");
            return data;
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
        catch (JsonException ex) { throw new InvalidDataException("无法读取本地复盘数据。", ex); }
    }

    public RunTimeline Save(RunTimeline run)
    {
        WithMutex(path, () =>
        {
            var history = ReadHistory();
            // Reconnects preserve Start even for old drafts. Keep the original local link on promotion.
            var saved = history.FirstOrDefault(r => r.Start == run.Start && r.Mode == run.Mode);
            if (saved != null && saved.Id != run.Id)
            {
                if (!saved.EndEstimated || run.EndEstimated)
                {
                    run = saved;
                    return;
                }
                run = run with { Id = saved.Id };
            }
            WriteAtomic(path, history.Where(r => r.Id != run.Id).Prepend(run));
        });
        return run;
    }

    internal RunTimelineDraft? ReadDraft(Action<RunTimeline>? onExpired = null)
    {
        RunTimelineDraft? draft = null;
        RunTimeline? expired = null;
        WithMutex(draftPath, () =>
        {
            draft = LoadDraft();
            if (draft == null || !draft.Expired(DateTimeOffset.Now)) return;
            if (draft.Solo && draft.Complete(null) is { } run) expired = Save(run);
            File.Delete(draftPath);
            draft = null;
        });
        if (expired != null) onExpired?.Invoke(expired);
        return draft;
    }

    private RunTimelineDraft? LoadDraft()
    {
        try
        {
            using var file = File.OpenRead(draftPath);
            var draft = JsonSerializer.Deserialize<RunTimelineDraft>(file);
            if (draft != null && draft.Valid()) return draft;
            throw new InvalidDataException("本地复盘草稿结构无效。");
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            ProfileLayout.Quarantine(draftPath, "Timeline", ex);
            return null;
        }
    }

    public RunTimeline? PromoteMatchingDraft(IReadOnlyList<SklandHistoryRecord> history, SklandHistoryService catalogue)
    {
        RunTimeline? completed = null;
        WithMutex(draftPath, () =>
        {
            if (LoadDraft() is not { Solo: true } draft || draft.Complete(null) is not { } run) return;
            var match = history.Where(row => Matches(run, row, catalogue))
                .MinBy(row => (row.StartTime!.Value - run.Start).Duration());
            if (match == null && !draft.Expired(DateTimeOffset.Now)) return;
            if (match?.EndTime is { } end) run = run with { End = end, EndEstimated = false };
            completed = Save(run);
            File.Delete(draftPath);
        });
        return completed;
    }

    internal void SaveDraft(RunTimelineDraft draft) => WithMutex(draftPath, () => WriteAtomic(draftPath, draft));

    internal void ClearDraft() => WithMutex(draftPath, () =>
    {
        try { File.Delete(draftPath); }
        catch (DirectoryNotFoundException) { /* No draft has been saved. */ }
    });

    private static void WithMutex(string path, Action action)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
        using var mutex = new Mutex(false, @"Local\HongxueCompanion.Timeline." + key);
        try { mutex.WaitOne(); }
        catch (AbandonedMutexException) { /* Atomic replacement leaves the last complete archive readable. */ }
        try { action(); }
        finally { mutex.ReleaseMutex(); }
    }

    private static void WriteAtomic<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, value);
                file.Flush(true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    public static Dictionary<string, RunTimeline> Associate(IEnumerable<RunTimeline> runs,
        IReadOnlyList<SklandHistoryRecord> history, SklandHistoryService catalogue)
    {
        Dictionary<string, RunTimeline> result = [];
        foreach (var run in runs.OrderByDescending(r => r.End))
        {
            var candidates = history.Where(row => !result.ContainsKey(row.Id) && Matches(run, row, catalogue))
                .OrderBy(row => Math.Abs(((row.EndTime ?? row.StartTime)!.Value -
                    (row.EndTime.HasValue ? run.End : run.Start)).TotalSeconds));
            result.Add(candidates.FirstOrDefault()?.Id ?? LocalId(run), run);
        }
        return result;
    }

    private static bool Solo(string mode) => mode.StartsWith("规程等级", StringComparison.Ordinal)
        || mode is "入门协议" or "极速模拟";

    private static bool Matches(RunTimeline run, SklandHistoryRecord row, SklandHistoryService catalogue)
    {
        var tolerance = TimeSpan.FromMinutes(3);
        if (SklandSeasonStatistics.Season(row) != SklandSeasonStatistics.SequenceOne || row.PlayedAt == null ||
            row.StartTime is { } start && (start - run.Start).Duration() > tolerance) return false;
        if (run.EndEstimated)
        {
            // A solo run can be ended in the lobby hours after its last battle packet.
            if (row.Mode != SklandHistoryMode.Solo || row.StartTime == null ||
                row.EndTime is { } end && run.End - end > tolerance) return false;
        }
        else if (row.EndTime is { } end && (end - run.End).Duration() > tolerance) return false;
        if (row.Mode != SklandHistoryMode.All && Solo(run.Mode) != (row.Mode == SklandHistoryMode.Solo)) return false;
        var difficulty = row.DifficultyLabel.Replace(" ", "");
        if (difficulty.StartsWith("规程等级", StringComparison.Ordinal) && difficulty.Contains('-'))
        {
            var range = difficulty[4..].Split('-');
            if (!run.Mode.StartsWith("规程等级", StringComparison.Ordinal) || !int.TryParse(run.Mode.AsSpan(4), out int level)
                || !int.TryParse(range[0], out int low) || !int.TryParse(range[1], out int high)
                || level < low || level > high) return false;
        }
        else if (run.Mode.Length > 0 && difficulty != run.Mode &&
            (row.ModeLabel.Length > 0 || row.Difficulty.Length > 0)) return false;
        foreach (var boss in row.Bosses)
        {
            string expected = boss.IsHidden ? run.HiddenBoss : run.Boss;
            string? name = CaptureContract.Bosses.FirstOrDefault(b => b.Key == boss.Id).Name
                ?? row.Names?.Bosses.GetValueOrDefault(boss.Id);
            if (expected.Length > 0 && name != null && name != expected) return false;
        }
        var squad = run.Rounds.LastOrDefault(r => r.Locked)?.Units.Where(u => u.Row >= 0)
            .Select(u => u.Name).ToHashSet() ?? [];
        var official = row.Operators.Select(op => catalogue.FindOperator(row, op.CharId)?.Name
            ?? row.Names?.Operators.GetValueOrDefault(op.CharId) ?? op.CharId).ToHashSet();
        int common = official.Count(squad.Contains);
        return common > 0 && common * 2 >= Math.Max(squad.Count, official.Count);
    }

    public static string LocalId(RunTimeline run) => $"local-{run.Id:N}";

    public static SklandHistoryRecord LocalRecord(RunTimeline run)
    {
        var last = run.Rounds.Last(r => r.Locked);
        return new(LocalId(run), "", [.. last.Units.Where(u => u.Row >= 0)
            .Select(u => new SklandHistoryOperator(u.Name, u.Elite, "", ""))], [], false, run.Start, run.End,
            run.Spend, null, [], [], Solo(run.Mode) ? "SOLO" : "MULTI", run.Mode, last.Round, "",
            SklandSeasonStatistics.SequenceOne) { ModeLabel = run.Mode };
    }

    public static int? FinalLayer(RunTimeline run, RunRound round, RunBond bond, SklandHistoryRecord record)
    {
        if (round != run.Rounds[^1] || !round.Locked) return null;
        // Older archives may only have the official boss result.
        if (!round.Boss && round.BossDamage == null && !record.Bosses.Any(b => b.IsKilled)) return null;
        return record.Covenants.FirstOrDefault(c => !c.IsStunt &&
            PassiveBanSync.Names.GetValueOrDefault(SklandHistoryService.NormalizeBondId(c.Id) + "Ship") == bond.Name)?.Layer;
    }
}
