using System.Collections.ObjectModel;
using HongxueCompanion.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace HongxueCompanion.Core.ViewModels;

public partial class BossHealthViewModel : ObservableObject
{
    [ObservableProperty]
    private BossPanel? _panel;

    public void SetBoss(BossInfo? boss, string? displayName = null)
    {
        Panel = boss == null ? null : new BossPanel(boss, displayName);
        SetHealthLevels(boss?.Hp ?? []);
    }

    /// <summary>单人：极速模拟与规程等级 1–20。</summary>
    [ObservableProperty]
    private ObservableCollection<BossHpCell> _bossHpSingle = [];

    /// <summary>多人：标准 / 险境 / 绝境 / 终极模拟。</summary>
    [ObservableProperty]
    private ObservableCollection<BossHpCell> _bossHpMulti = [];

    [ObservableProperty]
    private bool _bossHasHiddenForm;

    public int? RegulationLevel
    {
        get => CurrentMode is { } mode && mode.StartsWith("规程等级") ? int.Parse(mode["规程等级".Length..]) : null;
        set => CurrentMode = value is { } level ? $"规程等级{level}" : null;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurrentBossHp), nameof(FeaturedHp))]
    private BossHpCell? _currentBossHp;

    public bool HasCurrentBossHp => CurrentBossHp is not null;
    public BossHpCell? FeaturedHp => CurrentBossHp ?? (HistoryBossHp.Count == 1 ? HistoryBossHp[0] : null);
    public IEnumerable<BossHpCell> OtherBossHpSingle => BossHpSingle.Where(cell => cell.Name != CurrentBossHp?.Name).Except(HistoryBossHp);

    public IReadOnlyList<BossHpCell> HistoryBossHp { get; private set; } = [];
    public IEnumerable<BossHpCell> OtherBossHpMulti => BossHpMulti.Where(cell => cell.Name != CurrentBossHp?.Name).Except(HistoryBossHp);

    public void SelectHistoryDifficulty(string difficulty)
    {
        const string prefix = "规程等级";
        var mode = difficulty.Replace(" ", "");
        if (mode.StartsWith(prefix) && mode[prefix.Length..].Split('-') is [var first, var last]
            && int.TryParse(first, out int low) && int.TryParse(last, out int high))
        {
            HistoryBossHp = BossHpSingle.Where(cell => cell.Name.StartsWith(prefix)
                && int.TryParse(cell.Name.AsSpan(prefix.Length), out int level) && low <= level && level <= high).ToArray();
        }
        else
            HistoryBossHp = BossHpSingle.Concat(BossHpMulti).Where(cell => cell.Name == mode).ToArray();

        OtherBossHpExpanded = HistoryBossHp.Count == 0;
        OnPropertyChanged(nameof(HistoryBossHp));
        OnPropertyChanged(nameof(FeaturedHp));
        OnPropertyChanged(nameof(OtherBossHpSingle));
        OnPropertyChanged(nameof(OtherBossHpMulti));
    }

    [ObservableProperty]
    private bool _otherBossHpExpanded = true;

    private void RefreshCurrentBossHp()
    {
        CurrentBossHp = BossHpSingle.Concat(BossHpMulti).FirstOrDefault(cell => cell.Name == CurrentMode);
        OtherBossHpExpanded = CurrentBossHp is null;
        OnPropertyChanged(nameof(OtherBossHpSingle));
        OnPropertyChanged(nameof(OtherBossHpMulti));
    }

    /// <summary>Mode name read from the shop HUD (规程等级 N / …模拟); highlights that HP cell.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RegulationLevel))]
    private string? _currentMode;

    partial void OnCurrentModeChanged(string? value)
    {
        MarkCurrentMode();
        RefreshCurrentBossHp();
    }

    private void MarkCurrentMode()
    {
        foreach (var list in new[] { BossHpSingle, BossHpMulti })
            for (int i = 0; i < list.Count; i++)
                if (list[i].IsCurrent != (list[i].Name == CurrentMode))
                    list[i] = list[i] with { IsCurrent = list[i].Name == CurrentMode };
    }

    public void SetHealthLevels(IReadOnlyList<BossHpLevel> levels)
    {
        BossHpSingle = new(levels.Where(h => h.Group != "multi").Select(BossHpCell.From));
        BossHpMulti = new(levels.Where(h => h.Group == "multi").Select(BossHpCell.From));
        BossHasHiddenForm = levels.Any(h => h.HiddenHp.HasValue);
        MarkCurrentMode();
        RefreshCurrentBossHp();
    }
}
