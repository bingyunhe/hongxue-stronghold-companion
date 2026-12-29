using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using HongxueCompanion.Core;
using HongxueCompanion.Core.Services;
using Microsoft.Win32;

namespace HongxueCompanion.App.Windows;

public partial class FeedbackWindow : Window
{
    private FeedbackReport _report;
    internal event Action? CrashExported;

    internal void ShowCrashIssue()
    {
        FeedbackTabs.SelectedIndex = 1;
        DescriptionBox.Text = _report.Crash?.Summary ?? "";
    }

    private readonly string _mainDirectory;
    private readonly Action<ProcessStartInfo> _openGuideLocation;
    private readonly Action<Window, string> _showGuidePrompt;
    private int _exportTab;
    private RecognitionSample? SelectedRecord => EventChoice.SelectedItem as RecognitionSample;

    internal void ShowFeedbackDialog(OcrScannerService? desktopScanner)
    {
        if (desktopScanner == null || (desktopScanner.DesktopDialogEpoch & 1) != 0)
        {
            ShowDialog();
            return;
        }
        desktopScanner.SetDesktopDialogVisible(true);
        try { ShowDialog(); }
        finally { desktopScanner.SetDesktopDialogVisible(false); }
    }

    public FeedbackWindow(FeedbackReport report)
        : this(report, AppContext.BaseDirectory,
            startInfo => { using var process = Process.Start(startInfo); },
            (owner, message) => MessageBox.Show(owner, message, "反馈与诊断", MessageBoxButton.OK, MessageBoxImage.Information))
    {
    }

    internal FeedbackWindow(FeedbackReport report, string mainDirectory, Action<ProcessStartInfo> openGuideLocation,
        Action<Window, string> showGuidePrompt)
    {
        _report = report;
        _mainDirectory = mainDirectory;
        _openGuideLocation = openGuideLocation;
        _showGuidePrompt = showGuidePrompt;
        InitializeComponent();
        WindowUiScale.PrepareCentered(this);
        if (report.LocalChecks != null)
        {
            EnvironmentDetails.Text = report.LocalChecks;
            EnvironmentPanel.Visibility = Visibility.Visible;
        }
        foreach (var game in report.Samples.Where(s => s.GameRecords.Count > 0))
        {
            var check = new CheckBox { Content = game.Label, Tag = game, IsChecked = game.GameRecords.Any(r => r.Pending) };
            check.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
            check.Click += OnBatchSelection;
            GameChecks.Children.Add(check);
        }
        FeedbackTabs.SelectionChanged += OnTabChanged;
        PreviewMode.SelectionChanged += OnPreviewModeChanged;
        Closed += (_, _) => PreviewBox.Clear();
        EventChoice.SelectionChanged += (_, _) => UpdateRecord();
        FrameChoice.SelectionChanged += (_, _) => UpdateScreenshot();
        MarkChoice.SelectionChanged += OnMarkChanged;
        ExpectedBox.TextChanged += OnExpectedChanged;
        DescriptionBox.TextChanged += (_, _) => StatusText.Text = "反馈包仅保存到本机。";
        ScreenshotChoice.Checked += OnBatchSelection;
        ScreenshotChoice.Unchecked += OnBatchSelection;
        SingleScreenshotChoice.Checked += OnSingleScreenshot;
        SingleScreenshotChoice.Unchecked += OnSingleScreenshot;
        SingleScreenshotChoice.IsEnabled = report.Recognition is { Frame.Length: > 0 };
        SingleRecognitionText.Text = report.Recognition is { } snapshot
            ? $"最近识别 · {snapshot.CapturedAt.LocalDateTime:MM-dd HH:mm:ss} · {snapshot.Source}"
                + (snapshot.Frame.Length > 0 ? "。截图可能含游戏昵称或聊天内容。" : " · 仅保留识别结果")
            : "暂无识别记录。";
        PendingScope.IsChecked = true;
        RecordsTab.IsEnabled = report.Samples.Length > 0 || report.Recognition is not null;
        FeedbackTabs.SelectedIndex = RecordsTab.IsEnabled ? 0 : 1;
        RecordChoicePanel.Visibility = report.Samples.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        EventChoice.ItemsSource = report.Samples;
        if (report.Samples.Length > 0) EventChoice.SelectedIndex = 0;
        else UpdateRecord();
    }

    private void UpdateRecord()
    {
        var sample = SelectedRecord;
        MarkPanel.Visibility = sample is { Cases.Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        MarkChoice.ItemsSource = sample?.Cases;
        MarkChoice.SelectedIndex = sample is { Cases.Length: > 0 } ? 0 : -1;
        RecognitionText.Text = sample?.Result ?? SingleRecognitionText.Text;
        FrameChoice.ItemsSource = sample?.Frames;
        FrameChoice.SelectedIndex = (sample?.Frames.Length ?? 0) - 1;
        FrameChoicePanel.Visibility = sample is { Frames.Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        BatchPanel.Visibility = sample is { GameRecords.Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        ScreenshotChoice.IsEnabled = sample is not null
            ? sample.Frames.Length > 0 || sample.GameRecords.Any(r => r.Frames.Length > 0)
            : SingleScreenshotChoice.IsEnabled;
        ScreenshotChoice.IsChecked = sample is { IsGameReport: true } && ScreenshotChoice.IsEnabled;
        UpdateScreenshot();
        RefreshBatch();
    }

    private RecognitionSample[] BatchRecords() => GameChecks.Children.OfType<CheckBox>()
        .Where(c => SelectedScope.IsChecked != true || c.IsChecked == true)
        .SelectMany(c => ((RecognitionSample)c.Tag).GameRecords)
        .Where(r => SelectedScope.IsChecked == true || r.Pending).ToArray();

    private void OnSelectAllGames(object sender, RoutedEventArgs e)
    {
        foreach (CheckBox check in GameChecks.Children) check.IsChecked = true;
        RefreshBatch();
    }

    private void OnBatchSelection(object sender, RoutedEventArgs e) => RefreshBatch();

    private void RefreshBatch()
    {
        bool question = _exportTab == 1;
        GamePicker.Visibility = BatchPanel.Visibility == Visibility.Visible && SelectedScope.IsChecked == true
            ? Visibility.Visible : Visibility.Collapsed;
        if (BatchPanel.Visibility != Visibility.Visible)
        {
            var sample = SelectedRecord;
            int framesInRecord = sample?.Frames.Length ?? (SingleScreenshotChoice.IsEnabled ? 1 : 0);
            var bytesInRecord = sample?.Frames.Sum(frame => (long)frame.Image.Length) ?? _report.Recognition?.Frame.Length ?? 0;
            bool include = ScreenshotChoice.IsChecked == true;
            BatchSummary.Text = $"当前识别记录 · {(include ? framesInRecord : 0)} 张截图 · 预计 {(include ? bytesInRecord / 1024d : 0):N0} KB";
            ExportButton.Content = question ? "导出反馈包" : "导出识别记录";
            ExportButton.IsEnabled = true;
            return;
        }
        var records = BatchRecords();
        var frames = ScreenshotChoice.IsChecked == true ? records.SelectMany(r => r.Frames).ToArray() : [];
        var bytes = frames.Sum(frame => (long)frame.Image.Length) + records.Sum(r => 512L + System.Text.Encoding.UTF8.GetByteCount(r.Result + r.Kind + r.Note + string.Join("",r.Actions)));
        BatchSummary.Text = $"{records.Select(r => r.Game).Distinct().Count()} 局 · {records.Length} 条记录 · {frames.Length} 张截图 · 预计 {bytes/1024d:N0} KB";
        ExportButton.Content = question ? "导出反馈包" : SelectedScope.IsChecked == true ? "导出所选对局" : "导出未导出记录";
        ExportButton.IsEnabled = question || records.Length > 0;
    }

    private void OnMarkChanged(object sender, SelectionChangedEventArgs e)
    {
        var i = MarkChoice.SelectedIndex;
        if (i >= 0 && SelectedRecord is { } sample)
            ExpectedBox.Text = sample.Cases[i].Expected;
    }

    private void OnExpectedChanged(object sender, TextChangedEventArgs e)
    {
        int i = MarkChoice.SelectedIndex;
        if (i >= 0 && SelectedRecord is { IsGameReport: true } sample)
        {
            if (sample.Cases[i].Expected == ExpectedBox.Text) return;
            if (sample.GameRecords.Count > 0)
            {
                try { FieldFeedback.SetNote(sample,i,ExpectedBox.Text); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { StatusText.Text = "说明未能保存，请检查本地存储。"; return; }
            }
            sample.Cases[i] = sample.Cases[i] with { Expected = ExpectedBox.Text };
            RefreshBatch();
        }
    }

    private string Category => ((ComboBoxItem)CategoryBox.SelectedItem).Content.ToString()!;

    private void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != FeedbackTabs) return;
        var tab = FeedbackTabs.SelectedIndex;
        if (tab != 2)
        {
            if (tab is 0 or 1) _exportTab = tab;
            PreviewBox.Clear();
            RefreshBatch();
            return;
        }
        if (PreviewMode.SelectedIndex != _exportTab) PreviewMode.SelectedIndex = _exportTab;
        else UpdatePreview();
    }

    private void OnPreviewModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != PreviewMode || FeedbackTabs.SelectedIndex != 2 || PreviewMode.SelectedIndex < 0) return;
        _exportTab = PreviewMode.SelectedIndex;
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        RefreshBatch();
        PreviewBox.Text = _exportTab == 1
            ? $"{(SingleScreenshotChoice.IsChecked == true ? "包含 1 张截图" : "0 张截图")}\n\n" +
                (_report with { Selected = null }).PreviewSummary(Category, DescriptionBox.Text, StepsBox.Text)
            : BatchPanel.Visibility == Visibility.Visible
                ? BatchSummary.Text + "\n\n" + _report.Diagnostics + "\n\n" + string.Join("\n", BatchRecords()
                    .Select(r => FeedbackReport.Sanitize($"{r.Label} · {r.Result} {r.Note}")))
                : BatchSummary.Text + "\n\n" + (_report with { Selected = SelectedRecord }).PreviewSummary("识别有误", "对局识别核对", "");
        PreviewBox.ScrollToHome();
    }

    private void UpdateScreenshot()
    {
        var bytes = FrameChoice.SelectedItem is SampleFrame frame ? frame.Image : SelectedRecord is null ? _report.Recognition?.Frame : null;
        ScreenshotPreview.Source = bytes is { Length: > 0 } ? DecodePreview(bytes) : null;
        NoPreview.Visibility = ScreenshotPreview.Source is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSingleScreenshot(object sender, RoutedEventArgs e)
    {
        SingleScreenshotPreview.Source = SingleScreenshotChoice.IsChecked == true && _report.Recognition is { Frame.Length: > 0 } snapshot
            ? DecodePreview(snapshot.Frame) : null;
        SingleScreenshotPreview.Visibility = SingleScreenshotPreview.Source is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private static BitmapImage DecodePreview(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = 700;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private async void OnExport(object sender, RoutedEventArgs e)
    {
        bool question = _exportTab == 1;
        if (question && string.IsNullOrWhiteSpace(DescriptionBox.Text))
        {
            StatusText.Text = "请先填写问题描述。";
            FeedbackTabs.SelectedIndex = 1;
            DescriptionBox.Focus();
            return;
        }
        var dialog = new SaveFileDialog
        {
            Title = "保存反馈包", Filter = "反馈包 (*.zip)|*.zip",
            FileName = $"鸿雪反馈-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
            OverwritePrompt = false
        };
        if (dialog.ShowDialog(this) != true) return;
        ExportButton.IsEnabled = false;
        var category = question ? Category : "识别有误";
        var description = question ? DescriptionBox.Text : "对局识别核对";
        var steps = question ? StepsBox.Text : "";
        var include = question ? SingleScreenshotChoice.IsChecked == true : ScreenshotChoice.IsChecked == true;
        var report = _report with { Selected = question ? null : SelectedRecord };
        var records = !question && BatchPanel.Visibility == Visibility.Visible ? BatchRecords() : null;
        IsEnabled = false;
        try
        {
            await Task.Run(() => report.Export(dialog.FileName, category, description, steps, include, records));
            if (_report.Crash != null)
            {
                _report = _report with { Crash = null };
                CrashExported?.Invoke();
            }
            StatusText.Text = "反馈包已保存。可打开反馈页面，填写问题并手动附上 ZIP 文件。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.Warn("Feedback", $"Export failed: {ex.Message}");
            StatusText.Text = "保存失败，请选择新的文件名或可写目录。";
        }
        finally
        {
            IsEnabled = true;
            if (FeedbackTabs.SelectedIndex == 2) UpdatePreview();
            else RefreshBatch();
        }
    }

    internal static ProcessStartInfo? LocateGuide(string installationDirectory)
    {
        var path = Path.Combine(installationDirectory, "问题排查指南.md");
        return File.Exists(path) ? new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true } : null;
    }

    private void OnOpenTroubleshootingGuide(object sender, RoutedEventArgs e)
    {
        var directory = _mainDirectory;
        try
        {
            directory = UpdateService.ResolveInstallationDirectory(directory);
            _openGuideLocation(LocateGuide(directory) ?? new ProcessStartInfo(directory) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException
            or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            StatusText.Text = $"无法打开资源管理器，请手动打开目录：{directory}";
        }
        _showGuidePrompt(this, "把问题排查指南发给任意AI，让AI帮你描述");
    }

    private void OnOpenIssue(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://github.com/bingyunhe/hongxue-stronghold-companion/issues/new") { UseShellExecute = true });
        }
        catch (Win32Exception ex)
        {
            AppLogger.Warn("Feedback", $"Could not open issue page: {ex.Message}");
            StatusText.Text = "无法打开浏览器，请通过项目地址进入 Issues 提交反馈。";
        }
    }
    private void OnClose(object sender, RoutedEventArgs e) => Close();
    private void OnTitleBarDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
}
