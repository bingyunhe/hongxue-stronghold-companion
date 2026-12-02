using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Core.ViewModels;

public class BanViewModel
{
    private readonly HashSet<string> _bannedNames = [];
    private readonly HashSet<string> _automaticNames = [];
    private readonly HashSet<string> _bannedCovenants = [];

    public IReadOnlySet<string> MissingCovenants { get; private set; } = new HashSet<string>();
    public IReadOnlySet<string> BannedNames => _bannedNames;
    public IReadOnlySet<string> BannedCovenants => _bannedCovenants;
    public bool IsCovenantBanned(string name) => _bannedCovenants.Contains(name);

    public void SetCovenantBans(IEnumerable<string> names, IReadOnlySet<string>? missing = null)
    {
        MissingCovenants = missing ?? new HashSet<string>();
        _bannedCovenants.Clear();
        _bannedCovenants.UnionWith(MissingCovenants);
        foreach (var name in names)
            if (!string.IsNullOrWhiteSpace(name)) _bannedCovenants.Add(name);
        BansChanged?.Invoke();
    }

    public event Action? BansChanged;

    public bool IsBanned(string name) => _bannedNames.Contains(name);

    public string? UnavailableReason(Operator op, PlannerStrategy strategy)
    {
        if (IsBanned(op.Name)) return "干员被禁";
        if (CovenantBanRules.HasMissingCovenant(op, MissingCovenants)) return "本局缺少盟约";
        if (CovenantBanRules.IsExcluded(op, BannedCovenants)) return "盟约被禁";
        if (op.RequiredStrategyId.Length > 0 && op.RequiredStrategyId != PlannerStrategies.StrategyId(strategy))
            return "策略不符";
        return null;
    }

    /// <summary>
    /// Replaces the current ban list with the provided names.
    /// Used both on initial load and when a new match ban screen is detected
    /// (auto-clears the previous run's bans before applying the new set).
    /// </summary>
    public void SetBans(IEnumerable<string> names)
    {
        _bannedNames.Clear();
        _automaticNames.Clear();
        foreach (var name in names)
            if (!string.IsNullOrWhiteSpace(name))
            {
                _bannedNames.Add(name);
                _automaticNames.Add(name);
            }
        BansChanged?.Invoke();
    }

    public void ToggleBan(string name)
    {
        _automaticNames.Remove(name);
        if (!_bannedNames.Remove(name))
            _bannedNames.Add(name);
        BansChanged?.Invoke();
    }

    public void ClearBans()
    {
        _bannedNames.Clear();
        _automaticNames.Clear();
        SetCovenantBans([]);
    }

    public void ClearRunBans()
    {
        _bannedNames.ExceptWith(_automaticNames);
        _automaticNames.Clear();
        SetCovenantBans([]);
    }
}
