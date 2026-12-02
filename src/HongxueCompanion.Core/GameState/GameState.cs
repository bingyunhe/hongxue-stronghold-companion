using CommunityToolkit.Mvvm.ComponentModel;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.GameState;

public partial class GameState : ObservableObject
{
    [ObservableProperty]
    private int _currentRound;

    [ObservableProperty]
    private int _gold;

    /// <summary>Terminal level read from the shop's upgrade card (0 = unknown).</summary>
    [ObservableProperty]
    private int _terminalLevel;

    [ObservableProperty]
    private List<(string Name, int Count)> _fieldOperators = [];

    [ObservableProperty]
    private List<(string Name, int Count)> _benchOperators = [];

    [ObservableProperty]
    private List<ShopItem> _shopItems = [];

    [ObservableProperty]
    private Dictionary<string, int> _covenantCounts = new();
}
