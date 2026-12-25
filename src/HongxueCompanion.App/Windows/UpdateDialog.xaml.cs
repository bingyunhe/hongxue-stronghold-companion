using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Text.RegularExpressions;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.App.Windows;

public partial class UpdateDialog : Window
{
    public event Action? DownloadRequested;
    public event Action? RestartRequested;
    private readonly Action<string> _openAddress;

    public UpdateDialog(UpdateInfo updateInfo) : this(updateInfo, ReleaseNoteLinks.Open) { }

    internal UpdateDialog(UpdateInfo updateInfo, Action<string> openAddress)
    {
        InitializeComponent();
        WindowUiScale.PrepareCentered(this);

        TitleText.Text = $"发现新版本 {updateInfo.TagName}";

        var currentVersion = Assembly.GetEntryAssembly()?.GetName().Version;
        CurrentVersionText.Text = currentVersion == new Version(0, 0, 0) || currentVersion is null
            ? "0.0.0 (dev)"
            : currentVersion.ToString(3);

        LatestVersionText.Text = updateInfo.Version;
        DownloadHintText.Text = updateInfo.DownloadSizeText;
        _openAddress = openAddress;
        RenderNotes(ReleaseNotesHost, updateInfo.ReleaseNotes);
        if (updateInfo.PreviousReleases.Count > 0)
        {
            HistoryItems.ItemsSource = updateInfo.PreviousReleases.Take(2);
            HistorySection.Visibility = Visibility.Visible;
        }
    }

    private void OnHistoryExpanded(object sender, RoutedEventArgs e)
    {
        var expander = (Expander)sender;
        if (NotesScroll.ActualHeight > 0) NotesScroll.Height = NotesScroll.ActualHeight;
        var body = (StackPanel)((Border)expander.Content).Child;
        if (body.Children.Count == 0)
            RenderNotes(body, ((PreviousRelease)expander.DataContext).ReleaseNotes);
    }

    private void RenderNotes(StackPanel host, string notes)
    {
        // 检查更新只展示更新内容，下载使用说明留在发布页和更新日志。
        var nextSection = Regex.Match(notes, @"(?m)^##[ \t]+下载与使用[ \t]*\r?$");
        if (nextSection.Success)
            notes = notes[..nextSection.Index];
        notes = string.IsNullOrWhiteSpace(notes) ? "（暂无更新说明）" : notes.Trim();
        ReleaseNoteLinks.RenderBlocks(host, notes, _openAddress,
            message => DownloadHintText.Text = message, fontSize: 11, lineHeight: 18);
    }

    /// <summary>把下载进度（0～1）与阶段文案同步到对话框。</summary>
    public void ReportProgress(double fraction, string? downloadNotice = null)
    {
        if (fraction >= 1)
        {
            ShowActions(ready: true);
            DownloadHintText.Text = (downloadNotice is null ? "" : $"{downloadNotice}，已使用 GitHub Releases 下载。\n")
                + "下载完成。可立即重启，或在退出时安装并重新打开。";
            return;
        }

        ShowProgress(fraction >= 0.85 ? 1 : fraction, indeterminate: false);
        DownloadHintText.Text = fraction switch
        {
            < 0.85 => "正在下载安装包…",
            < 0.92 => "正在校验安装包…",
            _ => "正在解压安装包…"
        };
    }

    public void ReportTransfer(UpdateTransferProgress transfer)
    {
        bool knownSize = transfer.TotalBytes > 0;
        var fraction = knownSize ? (double)transfer.ReceivedBytes / transfer.TotalBytes : 0;
        ShowProgress(fraction, indeterminate: !knownSize);
        var size = $"已下载 {transfer.ReceivedBytes / 1_000_000d:0.00}";
        if (knownSize) size += $" / {transfer.TotalBytes / 1_000_000d:0.00}";
        var speed = transfer.BytesPerSecond switch
        {
            double rate when rate >= 1_000_000 => $"  ·  {rate / 1_000_000d:0.0} MB/s",
            double rate => $"  ·  {rate / 1_000d:0.#} KB/s",
            _ => ""
        };
        DownloadHintText.Text = $"{size} MB{speed}";
    }

    public void ShowTransferStatus(string message)
    {
        ShowProgress(0, indeterminate: true);
        DownloadHintText.Text = message;
    }

    private void ShowProgress(double fraction, bool indeterminate)
    {
        DownloadActions.Visibility = Visibility.Collapsed;
        RestartActions.Visibility = Visibility.Collapsed;
        DialogProgress.Visibility = Visibility.Visible;
        DialogProgress.IsIndeterminate = indeterminate;
        ProgressPercentText.Visibility = indeterminate ? Visibility.Collapsed : Visibility.Visible;
        var percent = (int)Math.Round(Math.Clamp(fraction, 0, 1) * 100);
        DialogProgress.Value = percent;
        ProgressPercentText.Text = percent + "%";
    }

    public void ReportFailure(string reason, bool canResume = false)
    {
        DownloadButton.Content = canResume ? "继续下载" : "重试下载";
        DownloadHintText.Text = $"下载失败：{reason}。可点击“{DownloadButton.Content}”。";
        ShowActions(ready: false);
    }

    private void ShowActions(bool ready)
    {
        DownloadActions.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        RestartActions.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        DialogProgress.Visibility = Visibility.Collapsed;
        DialogProgress.IsIndeterminate = false;
        ProgressPercentText.Visibility = Visibility.Collapsed;
    }

    private void OnDownload(object sender, RoutedEventArgs e)
    {
        ReportProgress(0);
        DownloadRequested?.Invoke();
    }

    private void OnRestart(object sender, RoutedEventArgs e)
    {
        Close();
        RestartRequested?.Invoke();
    }

    private void OnTitleBarDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
