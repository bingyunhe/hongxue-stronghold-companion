using System.Windows;
using HongxueCompanion.Core.Data;

namespace HongxueCompanion.App.Windows;

public partial class SidePanelWindow
{
    private CrashReport? _pendingCrash;

    internal async Task InitCrashRecoveryAsync()
    {
        _pendingCrash = await Task.Run(() => CrashReportStore.TryRead(_settingsManager.DirectoryPath));
        CrashBanner.Visibility = _pendingCrash == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void OnDismissCrash(object sender, RoutedEventArgs e)
    {
        if (_pendingCrash is not { } report) return;
        CrashBanner.IsEnabled = FeedbackButton.IsEnabled = false;
        try
        {
            if (await Task.Run(() => CrashReportStore.TryClear(_settingsManager.DirectoryPath, report)))
                HideCrashBanner();
            else
            {
                await InitCrashRecoveryAsync();
                if (_pendingCrash != null) ShowToast("未能清除崩溃摘要，请检查配置目录权限。");
            }
        }
        finally { CrashBanner.IsEnabled = FeedbackButton.IsEnabled = true; }
    }

    private void HideCrashBanner()
    {
        _pendingCrash = null;
        CrashBanner.Visibility = Visibility.Collapsed;
    }
}
