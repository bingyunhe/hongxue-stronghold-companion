using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text.Json;
using System.Windows;
using HongxueCompanion.Core;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.App.Windows;

public partial class SidePanelWindow
{
    internal string GuideDirectory { get; init; } = AppContext.BaseDirectory;
    internal Action<ProcessStartInfo> OpenGuide { get; init; } = info => { using var process = Process.Start(info); };
    internal Func<Window, bool> ConfirmOnlineGuide { get; init; } = owner =>
        ConfirmDialog.Ask(owner, "AI 问题排查指南", "未找到本地指南文件，是否打开 GitHub 在线版？", "打开在线版");

    private void OnLocateGuide(object sender, RoutedEventArgs e)
    {
        try
        {
            var local = FeedbackWindow.LocateGuide(UpdateService.ResolveInstallationDirectory(GuideDirectory));
            if (local is not null)
            {
                OpenGuide(local);
                ShowToast("把问题排查指南与反馈包发给 AI，帮助定位问题。");
                return;
            }
            if (ConfirmOnlineGuide(this))
                OpenGuide(new ProcessStartInfo("https://github.com/bingyunhe/hongxue-stronghold-companion/blob/main/docs/" +
                    Uri.EscapeDataString("问题排查指南.md")) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException
            or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            AppLogger.Warn("Feedback", $"Open guide failed: {ex.Message}");
            ShowToast("无法打开指南，请从 GitHub 项目的 docs 目录查看《问题排查指南》。");
        }
    }

    internal Func<OverlayWindowSnapshot>? ReadOverlayWindow { get; set; }
    internal Func<OcrScannerService?>? DesktopScanner { get; set; }

    private OverlaySnapshot CaptureOverlay()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var markers = ShopMarkers.Settings;
        return new(BoardOverlayToggle.IsChecked == true, PlacementOverlayToggle.IsChecked == true,
            EnemyRouteOverlayToggle.IsChecked == true, HideOverlayWithAssistantToggle.IsChecked == true,
            new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator), ReadOverlayWindow?.Invoke(),
            markers.Mode, markers.Position, markers.Rules.Count(rule => rule.Enabled));
    }

    private async void OnOpenFeedback(object sender, RoutedEventArgs e)
    {
        CrashBanner.IsEnabled = FeedbackButton.IsEnabled = false;
        try
        {
            var overlay = CaptureOverlay();
            var store = HistoryView.TimelineStore;
            var passive = new PassiveCaptureSnapshot(PassiveCaptureToggle.IsChecked == true, _passiveStatus,
                store?.HasLocalTimeline == true, store?.HasLocalDraft == true, EnemyVm.PlannedRoundCount);
            var current = _dataReload?.Current.Resolver;
            var pending = _dataReload?.PendingSnapshot?.Resolver;
            var fellBack = _dataFellBack;
            var report = await Task.Run(() => FeedbackReport.Prepare(overlay, passive, current, pending, fellBack,
                _settingsManager.DirectoryPath));
            if (!IsLoaded) return;
            var dialog = new FeedbackWindow(report) { Owner = this };
            if (sender == ExportCrash) dialog.ShowCrashIssue();
            dialog.CrashExported += HideCrashBanner;
            dialog.ShowFeedbackDialog(DesktopScanner?.Invoke());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.Warn("Feedback", $"Prepare failed: {ex.Message}");
            ShowToast("无法读取诊断记录，请检查日志目录权限后重试。");
        }
        finally { CrashBanner.IsEnabled = FeedbackButton.IsEnabled = true; }
    }
}
