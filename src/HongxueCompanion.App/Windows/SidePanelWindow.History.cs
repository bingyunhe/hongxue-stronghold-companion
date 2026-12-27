using System.IO;
using System.Text.Json;
using System.Windows;
using HongxueCompanion.Core;
using HongxueCompanion.Core.Data;

namespace HongxueCompanion.App.Windows;

public partial class SidePanelWindow
{
    internal static Version AppVersion { get; } = typeof(SidePanelWindow).Assembly.GetName().Version!;
    private IReadOnlyList<UpdateHistoryEntry>? _history;

    private async Task LoadHistoryAsync()
    {
        try
        {
            _history = await Task.Run(() => UpdateHistory.Load(Path.Combine(AppContext.BaseDirectory, "data", "update-history.json")));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            AppLogger.Warn("UpdateHistory", $"Cannot read bundled history: {ex.Message}");
        }
    }

    private async void OnOpenUpdateHistory(object sender, RoutedEventArgs e)
    {
        if (_history is null) await InitWhatsNew(_hadExistingProfile);
        if (_history is null)
        {
            ShowToast("无法读取更新日志，请检查程序数据文件是否完整。");
            return;
        }
        ShowUpdateHistory();
    }

    private void ShowUpdateHistory()
    {
        if (!IsVisible) return;
        _whatsNewWindow?.Close();
        var reopen = false;
        new UpdateHistoryWindow(_history!, _whatsNew is null ? null : () => reopen = true)
            { Owner = this }.ShowDialog();
        if (reopen) ShowWhatsNew();
    }
}
