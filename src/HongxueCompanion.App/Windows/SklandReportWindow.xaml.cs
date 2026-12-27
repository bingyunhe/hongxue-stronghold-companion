using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HongxueCompanion.Core.Services;
using Microsoft.Win32;

namespace HongxueCompanion.App.Windows;

public partial class SklandReportWindow : Window
{
    public SklandReportWindow(string nickname, ImageSource? avatar, string profile, string season,
        SklandCareerSummary? career, SklandReport report, SklandHistoryRecord[] records)
    {
        InitializeComponent();
        WindowUiScale.PrepareCentered(this);
        // Keep the track flush with the header and clear of the resize border.
        ReportScroll.ApplyTemplate();
        var scrollBar = (ScrollBar)ReportScroll.Template.FindName("PART_VerticalScrollBar", ReportScroll);
        scrollBar.Margin = new Thickness(0, 0, 5, 0);
        Subtitle.Text = $"{nickname} · {season} · 本地归档 {records.Length} 局";
        DoctorAvatar.Show(nickname, avatar);
        DoctorName.Text = nickname;
        Progress.Text = profile.Length > 0 ? $"{profile} · {report.Progress}" : report.Progress;
        SeasonName.Text = season;
        ArchiveCount.Text = $"归档 {report.Totals.Games} 局";
        Trophies.Text = Count(report.Trophies);
        Likes.Text = $"收到点赞 {Count(report.Likes)}";
        Games.Text = report.Totals.Games.ToString();
        Completion.Text = $"完成率 {report.Totals.Rate}%";
        Peak.Text = Count(report.Peak?.Layer);
        PeakName.Text = report.Peak?.Name ?? "暂无叠层";
        BossKills.Text = (report.Totals.Hidden + report.Totals.Ordinary).ToString();
        HiddenKills.Text = $"隐秘击杀 {report.Totals.Hidden}";
        ShowPlaystyle(report);
        ShowHighlight(report.Highlight);
        NormalTotal.Text = $"常规总计 {career?.NormalTitles?.ToString() ?? "—"} 次";
        SpecialTotal.Text = $"总计 {career?.SpecialTitles?.ToString() ?? "—"} 次";
        Radar.SetCounts(career?.TitleTypeCounts);
        NormalTitles.ItemsSource = career?.NormalTitleItems;
        SpecialTitles.ItemsSource = career?.SpecialTitleItems;
        NormalCount.Text = $"常规 {NormalTitles.Items.Count} 项";

        var activity = SklandActivityHeatmap.Create(records, 16, DateTime.Today);
        ActivityGrid.SetData(activity);
        ActivityTotals.Text = $"总时长 {SklandSeasonStatistics.FormatDuration(activity.Duration)} · 最活跃单日 {activity.PeakGames} 局";
        ActivitySummary.Text = $"共 {activity.TotalGames} 局 · 最长连续 {activity.LongestStreak} 天 · 活跃 {activity.ActiveDays} 天";

        void UpdateTheme()
        {
            Banner.Background = (Brush)Resources[ThemeManager.IsNight ? "NightBanner" : "DayBanner"];
            if (report.Strategy is { HasSpecialBadge: true, IsMaster: true })
                MasterBadge.Background = (Brush)Resources[ThemeManager.IsNight ? "NightMasterBadge" : "DayMasterBadge"];
        }
        SourceInitialized += (_, _) =>
        {
            UpdateTheme();
            ThemeManager.Changed += UpdateTheme;
        };
        Closed += (_, _) => ThemeManager.Changed -= UpdateTheme;
    }

    private void OnReportSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        var narrow = e.NewSize.Width < 680;
        if (narrow == (Grid.GetRow(TitleColumn) == 1)) return;

        for (int i = 0; i < Playstyle.Children.Count; i++)
        {
            var card = (Border)Playstyle.Children[i];
            Grid.SetRow(card, narrow ? i : 0);
            Grid.SetColumn(card, narrow ? 0 : i);
            Grid.SetColumnSpan(card, narrow ? 3 : 1);
            card.Margin = narrow ? new Thickness(0, i == 0 ? 0 : 8, 0, 0)
                : new Thickness(0, 0, i == 2 ? 0 : 9, 0);
        }
        Grid.SetRow(TitleColumn, narrow ? 1 : 0);
        Grid.SetColumn(TitleColumn, narrow ? 0 : 1);
        Grid.SetColumnSpan(TitleColumn, narrow ? 2 : 1);
        Grid.SetColumnSpan(RadarCard, narrow ? 2 : 1);
        RadarCard.Margin = narrow ? new Thickness(0, 0, 0, 8) : new Thickness(0, 0, 10, 0);
    }

    private static string Count(int? value) => value?.ToString() ?? "—";

    private void ShowPlaystyle(SklandReport report)
    {
        if (report.Strategy is { } strategy)
        {
            StrategyName.Text = StrategyIcon.Text = strategy.Name;
            StrategyIcon.Source = strategy.IconPath;
            if (strategy.HasSpecialBadge)
            {
                MasterBadge.DataContext = strategy;
                StrategyBadgeText.Text = strategy.IsMaster ? "镀层标识" : "策略标识";
                if (strategy.IsMaster)
                {
                    MasterBadge.SetResourceReference(Border.BorderBrushProperty, "MasterBadgeBorderBrush");
                    StrategyBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "MasterBadgeTextBrush");
                }
                MasterBadge.Visibility = Visibility.Visible;
            }
            StrategyNote.Text = $"出战 {strategy.Games} 场 · 胜率 {strategy.WinRate}%";
            if (report.Alternate is { } other)
                StrategyNote.Text += $"\n次选「{other.Name}」胜率 {other.WinRate}%";
        }
        else
        {
            StrategyIcon.Visibility = Visibility.Collapsed;
            StrategyName.Text = "暂无策略记录";
        }
        if (report.Peak is { } peak)
        {
            BondName.Text = BondIcon.Covenant = peak.Name;
            PeakLayer.Text = $"最高 {peak.Layer} 层";
            BondNote.Text = $"出战 {peak.Games} 场";
            if (report.Common.Length > 0)
                BondNote.Text = "常用" + string.Join("、", report.Common.Select(b => $"{b.Name}（{b.Games} 场 / {b.Layer} 层）"));
        }
        else
        {
            LayerBadge.Visibility = BondIcon.Visibility = Visibility.Collapsed;
            BondName.Text = "暂无叠层记录";
        }
        TopOperators.ItemsSource = report.TopOperators;
        if (TopOperators.HasItems) NoOperators.Visibility = Visibility.Collapsed;
    }

    private void ShowHighlight(ReportHighlight? match)
    {
        if (match == null)
        {
            HighlightCard.Visibility = Visibility.Collapsed;
            return;
        }
        HighlightTitle.Text = match.Success ? "赛季高光 · 最高叠层通关局" : "赛季高光 · 最高叠层对局";
        MatchDifficulty.Text = match.Difficulty;
        MatchSummary.Text = $"{Count(match.Round)} 回合 · {match.Strategy}";
        MatchDate.Text = match.Date?.ToString("MM-dd") ?? "";
        if (match.Peak is { } peak) MatchLayer.Text = $"{peak.Name} {peak.Layer} 层";
        else MatchLayerBadge.Visibility = Visibility.Collapsed;
        MatchBosses.ItemsSource = match.Bosses;
        MatchSquad.ItemsSource = match.Squad.Concat(Enumerable.Repeat(new ReportOperator("", null), 8 - match.Squad.Length));
        MatchCosts.Text = $"花费 {Count(match.Coins)} · 击杀 {Count(match.Kills)}";
        MatchSync.Text = $"三连次数 {Count(match.SyncCount)}";
    }

    internal RenderTargetBitmap RenderShareImage()
    {
        // VisualBrush samples the live subtree, so apply the export options there as well.
        var rendering = ReportBody.ReadLocalValue(TextOptions.TextRenderingModeProperty);
        var formatting = ReportBody.ReadLocalValue(TextOptions.TextFormattingModeProperty);
        var previousOffset = ReportScroll.VerticalOffset;
        try
        {
            // Fractional scroll offsets can change the pixel alignment of the live subtree.
            if (previousOffset != 0)
            {
                ReportScroll.ScrollToVerticalOffset(0);
                ReportScroll.UpdateLayout();
            }
            TextOptions.SetTextRenderingMode(ReportBody, TextRenderingMode.Grayscale);
            TextOptions.SetTextFormattingMode(ReportBody, TextFormattingMode.Ideal);
            ReportBody.UpdateLayout();
            // Preserve the 720 DIP canvas even though the window frame and scrollbar consume part of it.
            var width = Math.Max(720, ReportBody.ActualWidth);
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(width * 2),
                (int)Math.Ceiling(ReportBody.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
            var drawing = new DrawingVisual();
            TextOptions.SetTextRenderingMode(drawing, TextRenderingMode.Grayscale);
            TextOptions.SetTextFormattingMode(drawing, TextFormattingMode.Ideal);
            using (var context = drawing.RenderOpen())
            {
                // Cover the rounded-up pixel bounds before compositing the translucent cards.
                context.DrawRectangle((Brush)FindResource("PanelBackgroundBrush"), null, new Rect(0, 0, bitmap.Width, bitmap.Height));
                // Keep the report padding in the body's coordinate space.
                var origin = new Point((width - ReportBody.ActualWidth) / 2, 0);
                var content = new VisualBrush(ReportContent)
                {
                    ViewboxUnits = BrushMappingMode.Absolute,
                    Viewbox = new Rect(ReportBody.RenderSize)
                };
                context.DrawRectangle(content, null, new Rect(origin, ReportBody.RenderSize));
            }
            bitmap.Render(drawing);
            bitmap.Freeze();
            return bitmap;
        }
        finally
        {
            Restore(TextOptions.TextRenderingModeProperty, rendering);
            Restore(TextOptions.TextFormattingModeProperty, formatting);
            if (previousOffset != 0)
            {
                ReportScroll.ScrollToVerticalOffset(previousOffset);
                ReportScroll.UpdateLayout();
            }
        }

        void Restore(DependencyProperty property, object value)
        {
            if (value == DependencyProperty.UnsetValue) ReportBody.ClearValue(property);
            else ReportBody.SetValue(property, value);
        }
    }

    internal static void WritePng(BitmapSource image, Stream stream)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        encoder.Save(stream);
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        try
        {
            var image = RenderShareImage();
            using var png = new MemoryStream();
            WritePng(image, png);
            png.Position = 0;
            var data = new DataObject();
            data.SetImage(image);
            data.SetData("PNG", png);
            Clipboard.SetDataObject(data, true);
            ExportStatus.Text = "分享图已复制";
        }
        catch (ExternalException ex) { ExportStatus.Text = $"复制失败，请重试。{ex.Message}"; }
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            FileName = $"卫戍协议个人战报-{DateTime.Now:yyyyMMdd-HHmmss}.png",
            DefaultExt = ".png", Filter = "PNG 图片|*.png"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var image = RenderShareImage();
            using (var file = dialog.OpenFile()) WritePng(image, file);
            ExportStatus.Text = "战报长图已保存";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExternalException)
        {
            ExportStatus.Text = $"保存失败。{ex.Message}";
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
