using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.ViewModels;

namespace HongxueCompanion.App.Windows;

public partial class SidePanelWindow
{
    private GameStartSettings _gameStartSettings = new();
    private bool _syncingGameStart = true;

    public void InitGameStartSettings(GameStartSettings settings)
    {
        _gameStartSettings = settings;
        SyncGameStartControls();
    }

    private void SyncGameStartControls()
    {
        _syncingGameStart = true;
        var enabled = _gameStartSettings.AutoNavigate;
        GameStartAutoNavigateToggle.IsChecked = enabled;
        GameStartWithLineups.SelectedIndex = (int)_gameStartSettings.WithLineups;
        GameStartWithoutLineups.SelectedIndex = (int)_gameStartSettings.WithoutLineups;
        GameStartFixLineups.IsChecked = _gameStartSettings.FixedTarget == GameStartFixedTarget.Lineups;
        GameStartFixPlanner.IsChecked = _gameStartSettings.FixedTarget == GameStartFixedTarget.Planner;
        GameStartWithLineups.IsEnabled = GameStartWithoutLineups.IsEnabled = enabled;
        GameStartFixLineups.IsEnabled = GameStartFixPlanner.IsEnabled = enabled;
        GameStartFixLineups.Opacity = GameStartFixPlanner.Opacity = enabled ? 1 : .65;
        _syncingGameStart = false;
        if (!enabled)
        {
            GameStartEffectiveTitle.Text = "已关闭自动跳转";
            GameStartEffectiveHint.Text = "游戏开始录入后保持当前页面，不再自动跳转。";
            return;
        }
        var lineup = _gameStartSettings.WithLineups == GameStartLineupPage.Available ? "本局可用" : "待确认";
        var planner = _gameStartSettings.WithoutLineups == GameStartPlannerPage.Automatic ? "自动推荐" : "设置目标";
        GameStartEffectiveTitle.Text = _gameStartSettings.FixedTarget switch
        {
            GameStartFixedTarget.Lineups => $"已固定到：我的阵容 · {lineup}",
            GameStartFixedTarget.Planner => $"已固定到：规划阵容 · {planner}",
            _ => "按阵容情况跳转"
        };
        GameStartEffectiveHint.Text = _gameStartSettings.FixedTarget == GameStartFixedTarget.None
            ? "本局可用或待确认至少有一套时进入我的阵容，否则进入规划阵容。"
            : "无论是否有可用阵容，识别成功后均进入此页。";
    }

    private async void OnGameStartAutoNavigateClick(object sender, RoutedEventArgs e)
    {
        _gameStartSettings = _gameStartSettings with { AutoNavigate = GameStartAutoNavigateToggle.IsChecked == true };
        SyncGameStartControls();
        await SavePreferenceAsync(() => _settingsManager.SaveGameStartSettingsAsync(_gameStartSettings), GameStartCard);
    }

    private async void OnGameStartPageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingGameStart) return;
        _gameStartSettings = _gameStartSettings with
        {
            WithLineups = (GameStartLineupPage)GameStartWithLineups.SelectedIndex,
            WithoutLineups = (GameStartPlannerPage)GameStartWithoutLineups.SelectedIndex
        };
        SyncGameStartControls();
        await SavePreferenceAsync(() => _settingsManager.SaveGameStartSettingsAsync(_gameStartSettings), GameStartCard);
    }

    private async void OnGameStartFixedClick(object sender, RoutedEventArgs e)
    {
        var button = (ToggleButton)sender;
        _gameStartSettings = _gameStartSettings with { FixedTarget = button.IsChecked == true
            ? ReferenceEquals(button, GameStartFixLineups) ? GameStartFixedTarget.Lineups : GameStartFixedTarget.Planner
            : GameStartFixedTarget.None };
        SyncGameStartControls();
        await SavePreferenceAsync(() => _settingsManager.SaveGameStartSettingsAsync(_gameStartSettings), GameStartCard);
    }

    public void NavigateAfterGameStart()
    {
        UpdateLineupRunInfo();
        if (!_gameStartSettings.AutoNavigate || LineupsTab.Visibility != Visibility.Visible) return;
        bool lineups = _gameStartSettings.FixedTarget == GameStartFixedTarget.Lineups
            || (_gameStartSettings.FixedTarget == GameStartFixedTarget.None
                && LineupVm.Recommendations.Any(r => r.Kind is RecommendationKind.Usable or RecommendationKind.BannedButFine or RecommendationKind.NeedsRepair));
        MainTabs.SelectedItem = LineupsTab;
        LineupsSegment.SelectedIndex = lineups ? 0 : 1;
        if (lineups)
        {
            LineupView.ShowRecommendations(_gameStartSettings.WithLineups == GameStartLineupPage.Available
                ? LineupAvailabilityFilter.Available : LineupAvailabilityFilter.Pending);
            return;
        }
        if (_gameStartSettings.WithoutLineups == GameStartPlannerPage.Automatic) PlannerVm.ShowAutoPageCommand.Execute(null);
        else PlannerVm.ShowGoalPageCommand.Execute(null);
    }
}
