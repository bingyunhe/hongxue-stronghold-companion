// Added for ASP Assistant Arknights on 2026-11-13; see NOTICE.
using System.Windows;
using System.Windows.Controls;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.App.Views;

/// <summary>This run's bans: banned covenants and operators, 截屏录入, 清除录入 and 清除 Ban 位.</summary>
public partial class RunBanView : UserControl
{
    public event Action? ClearBansRequested;
    public event Action? ClearRunRequested;
    public event Action? ManualScanRequested;

    public RunBanView() => InitializeComponent();

    private void OnClearBansClicked(object sender, RoutedEventArgs e) => ClearBansRequested?.Invoke();
    private void OnClearHighlightsClicked(object sender, RoutedEventArgs e) => ClearRunRequested?.Invoke();
    private void OnManualScanClicked(object sender, RoutedEventArgs e) => ManualScanRequested?.Invoke();

    public void SetBanSummary(IReadOnlyCollection<string> bannedCovenants, IReadOnlyList<Operator> bannedOperators,
        IReadOnlyList<string> availableCores, bool hasRecording)
    {
        var hasDetails = bannedCovenants.Count > 0 || bannedOperators.Count > 0;
        var recorded = hasRecording || hasDetails;
        ManualScanButton.Content = recorded ? "↻ 重录" : "截屏录入";
        BanBannerMeta.Text = !recorded ? "未录入本局信息"
            : availableCores.Count > 0 ? "本局完整可用核心盟约" : "本局无完整可用核心盟约";
        AvailableCorePills.ItemsSource = recorded ? availableCores : null;
        AvailableCorePills.Visibility = recorded && availableCores.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (!hasDetails) BanDetailsToggle.IsChecked = false;
        BanDetailsToggle.Visibility = hasDetails ? Visibility.Visible : Visibility.Collapsed;
        UnavailableCount.Text = bannedOperators.Count.ToString();
        AffectedCount.Text = bannedCovenants.Count.ToString();
        BanCovenantPills.ItemsSource = bannedCovenants.ToList();
        BanCovenantPills.Visibility = bannedCovenants.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        BannedOperators.ItemsSource = bannedOperators;
        BannedOperators.Visibility = bannedOperators.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void UpdateManualScanStatus(int pending)
    {
        ManualScanButton.IsEnabled = pending == 0;
        ManualScanStatusText.Text = $"{pending} 录入任务执行中";
        ManualScanStatusText.Visibility = pending > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetRecognitionHotkeyText(string? hotkey)
        => ManualScanButton.ToolTip = "打开游戏内的本局信息页后点击，录入 Ban 位、盟约和敌人"
            + (hotkey is null ? "（未设置快捷键）" : $"（{hotkey}）");

}
