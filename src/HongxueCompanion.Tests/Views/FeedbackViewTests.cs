using System.ComponentModel;
using System.Text.Json;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HongxueCompanion.App;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.Services.PassiveCapture;
using FluentAssertions;

namespace HongxueCompanion.Tests.Views;

internal static class FeedbackViewTests
{
    public static void Verify(GameShopTheme theme, bool night)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var appearance = new SidebarAppearance();
        WindowUiScale.Initialize(appearance);
        ThemeManager.Apply(theme, night);
        var output = Path.Combine(TestOutput.Directory, "feedback");
        Directory.CreateDirectory(output);
        var shot = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "ban-sample-1920x1080.png"));
        var now = DateTimeOffset.Now;
        var samples = new RecognitionSampleHistory();
        var id = samples.Begin("干员复核 · D8", 8);
        samples.Step(id, "点击前", shot);
        samples.Step(id, "详情仍是宴", shot);
        samples.Observe(shot, 8, now);
        var report = new FeedbackReport("版本：界面验证", "[WARN] [RoundEnemy] 回放日志",
            new(now, "商店识别", shot, "识别结果：风絮")) { Samples = samples.Freeze() };
        var directory = Directory.CreateTempSubdirectory("feedback-tabs-");
        var contrast = new Dictionary<string, double>();
        try
        {
            FieldFeedback.Save(directory.FullName, Guid.NewGuid(), report.Samples[0]);
            FieldFeedback.Save(directory.FullName, Guid.NewGuid(), report.Samples[0]);
            var dialog = new FeedbackWindow(report with { Samples = FieldFeedback.LoadGames(directory.FullName) })
                { Opacity = 0, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
            try
            {
                dialog.Show(); Pump();
                T Get<T>(string name) where T : FrameworkElement => (T)dialog.FindName(name);
                var root = (FrameworkElement)dialog.Content;
                var tabs = Get<TabControl>("FeedbackTabs");
                var scrollStyle = dialog.FindResource("SidePanelScrollViewer");
                Assert.Same(scrollStyle, dialog.RecordsControls.Style);
                Assert.Same(scrollStyle, Assert.IsType<ScrollViewer>(dialog.GameChecks.Parent).Style);
                Assert.Same(scrollStyle, Assert.IsType<ScrollViewer>(((TabItem)tabs.Items[1]).Content).Style);
                var export = Get<Button>("ExportButton");
                Get<Button>("GuideButton").Content.Should().Be("不知道怎么描述问题");
                VerifyFooter();
                tabs.Items.OfType<TabItem>().Select(t => t.Header).Should().Equal("对局记录导出", "问题与建议", "导出预览");
                tabs.SelectedIndex.Should().Be(0);
                Get<TextBox>("DescriptionBox").IsVisible.Should().BeFalse();
                Get<RadioButton>("PendingScope").IsChecked.Should().BeTrue();
                Get<StackPanel>("GamePicker").IsVisible.Should().BeFalse();
                export.Content.Should().Be("导出未导出记录");
                Get<TextBlock>("BatchSummary").Text.Should().Contain("2 局 · 2 条记录");
                Get<Image>("ScreenshotPreview").Source.Should().NotBeNull();
                var scope = Get<RadioButton>("SelectedScope");
                scope.IsChecked = true;
                scope.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump();
                var picker = Get<StackPanel>("GamePicker");
                picker.IsVisible.Should().BeTrue();
                var first = (CheckBox)Get<StackPanel>("GameChecks").Children[0];
                first.IsChecked = false;
                first.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Get<TextBlock>("BatchSummary").Text.Should().Contain("1 局 · 1 条记录");
                Get<CheckBox>("ScreenshotChoice").IsChecked = false;
                Get<TextBlock>("BatchSummary").Text.Should().Contain("0 张截图");
                Get<Image>("ScreenshotPreview").Source.Should().NotBeNull();
                Get<TextBox>("ExpectedBox").Text = "应为空格";
                FieldFeedback.LoadGames(directory.FullName).SelectMany(g => g.GameRecords)
                    .Should().Contain(r => r.Note == "应为空格");

                var footer = Get<Border>("Footer");
                var background = ((SolidColorBrush)dialog.Background).Color;
                var surface = Composite(((SolidColorBrush)dialog.FindResource("NeutralSurfaceBrush")).Color, background);
                var footerColor = Composite(((SolidColorBrush)footer.Background).Color, background);
                VerifyContrast("TitleText", Composite(((SolidColorBrush)((Border)((DockPanel)Get<TextBlock>("TitleText").Parent).Parent).Background).Color, background));
                VerifyContrast("StatusText", footerColor);
                foreach (var name in new[] { "RecognitionText", "PrivacyText", "BatchSummary" }) VerifyContrast(name, surface);
                foreach (var name in new[] { "GuideButton", "IssueButton", "ExportButton" })
                {
                    var button = Get<Button>(name);
                    contrast[name] = Ratio(((SolidColorBrush)button.Foreground).Color,
                        Composite(((SolidColorBrush)button.Background).Color, footerColor));
                    contrast[name].Should().BeGreaterThanOrEqualTo(4.5);
                }

                SaveTab("records", "ScreenshotPreview", "ExportButton", "IssueButton");
                tabs.SelectedIndex = 2; Pump();
                var preview = Get<TextBox>("PreviewBox");
                var mode = Get<ListBox>("PreviewMode");
                mode.Items.OfType<ListBoxItem>().Select(item => item.Content).Should().Equal("对局记录导出", "问题与建议");
                mode.SelectedIndex.Should().Be(0);
                preview.IsReadOnly.Should().BeTrue();
                preview.IsUndoEnabled.Should().BeFalse();
                preview.Text.Should().Contain("1 局 · 1 条记录").And.Contain("0 张截图").And.Contain(report.Environment);
                export.Content.Should().Be("导出所选对局");
                export.IsEnabled.Should().BeTrue();
                SaveTab("archive", "PreviewMode", "PreviewBox", "ExportButton", "IssueButton");

                mode.SelectedIndex = 1; Pump();
                preview.Text.Should().Contain("问题描述").And.Contain("近期日志");
                export.Content.Should().Be("导出反馈包");
                mode.SelectedIndex = 0; Pump();
                preview.Text.Should().Contain("1 局 · 1 条记录");

                tabs.SelectedIndex = 1; Pump();
                preview.Text.Should().BeEmpty();
                var description = Get<TextBox>("DescriptionBox");
                Get<Button>("ExportButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Get<TextBlock>("StatusText").Text.Should().Contain("请先填写");
                description.Text = "商店内风絮未高亮，希望检查识别结果。";
                Get<ComboBox>("CategoryBox").SelectedIndex = 1;
                Get<Expander>("StepsExpander").IsExpanded.Should().BeFalse();
                Get<TextBox>("StepsBox").Text = "加入追踪后刷新商店。";
                Get<CheckBox>("SingleScreenshotChoice").IsChecked = true;
                Get<Image>("SingleScreenshotPreview").Source.Should().NotBeNull();
                VerifyContrast("SingleRecognitionText", surface);
                SaveTab("issue", "DescriptionBox", "ExportButton", "IssueButton");
                tabs.SelectedIndex = 2; Pump();
                mode.SelectedIndex.Should().Be(1);
                export.Content.Should().Be("导出反馈包");
                preview.Text.Should().Contain("包含 1 张截图").And.Contain("风絮").And.Contain("回放日志");
                foreach (ListBoxItem item in mode.Items)
                {
                    var fill = (Border)item.Template.FindName("seg", item);
                    var cardColor = Composite(((SolidColorBrush)dialog.FindResource("CardBackgroundBrush")).Color, background);
                    var area = Composite(((SolidColorBrush)fill.Background).Color, cardColor);
                    var ratio = Ratio(((SolidColorBrush)item.Foreground).Color, area);
                    contrast[item.IsSelected ? "PreviewModeSelected" : "PreviewModeUnselected"] = ratio;
                    ratio.Should().BeGreaterThanOrEqualTo(4.5);
                }
                SaveTab("issue-preview", "PreviewMode", "PreviewBox", "ExportButton", "IssueButton");

                tabs.SelectedIndex = 0; Pump();
                preview.Text.Should().BeEmpty();
                var remaining = (CheckBox)Get<StackPanel>("GameChecks").Children[1];
                remaining.IsChecked = false;
                remaining.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                tabs.SelectedIndex = 2; Pump();
                mode.SelectedIndex.Should().Be(0);
                preview.Text.Should().Contain("0 局 · 0 条记录");
                export.IsEnabled.Should().BeFalse();
                mode.SelectedIndex = 1; Pump();
                preview.Text.Should().Contain("商店内风絮未高亮");
                export.Content.Should().Be("导出反馈包");
                export.IsEnabled.Should().BeTrue();

                tabs.SelectedIndex = 1;
                Get<CheckBox>("SingleScreenshotChoice").IsChecked = false;
                dialog.Width = dialog.MinWidth; dialog.Height = dialog.MinHeight;
                description.Text = string.Concat(Enumerable.Repeat("长问题描述与异常信息 ABC123。", 100));
                Pump();
                VerifyFooter(); VerifyBounds("DescriptionBox", horizontalOnly: true);
                Save(dialog, Path.Combine(output, $"{theme}-{night}-small.png"));
                tabs.SelectedIndex = 2; Pump();
                VerifyBounds("PreviewMode"); VerifyBounds("PreviewBox");
                preview.Text.Should().NotBeEmpty();

                void SaveTab(string name, params string[] elements)
                {
                    Pump();
                    foreach (var element in elements) VerifyBounds(element);
                    foreach (int dpi in theme == GameShopTheme.Closure ? new[] { 96, 144 } : new[] { 96 })
                        Save(dialog, Path.Combine(output, $"{theme}-{night}-{name}-{dpi}.png"), dpi);
                }

                void VerifyFooter()
                {
                    var previous = VerifyBounds("StatusText");
                    foreach (var name in new[] { "GuideButton", "IssueButton", "ExportButton" })
                    {
                        var button = Get<Button>(name);
                        var bounds = VerifyBounds(name);
                        bounds.Left.Should().BeGreaterThan(previous.Right, name);
                        button.ActualWidth.Should().BeGreaterThanOrEqualTo(
                            button.DesiredSize.Width - button.Margin.Left - button.Margin.Right - .5, name);
                        previous = bounds;
                    }
                }

                Rect VerifyBounds(string name, bool horizontalOnly = false)
                {
                    var element = Get<FrameworkElement>(name);
                    element.IsVisible.Should().BeTrue(name);
                    var bounds = element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize));
                    bounds.Left.Should().BeGreaterThanOrEqualTo(-.5, name);
                    bounds.Right.Should().BeLessThanOrEqualTo(root.ActualWidth + .5, name);
                    if (!horizontalOnly)
                    {
                        bounds.Top.Should().BeGreaterThanOrEqualTo(-.5, name);
                        bounds.Bottom.Should().BeLessThanOrEqualTo(root.ActualHeight + .5, name);
                    }
                    return bounds;
                }

                void VerifyContrast(string name, Color color)
                {
                    var value = Get<TextBlock>(name);
                    contrast[name] = Ratio(((SolidColorBrush)value.Foreground).Color, color);
                    contrast[name].Should().BeGreaterThanOrEqualTo(4.5);
                }
            }
            finally { dialog.Close(); }
            ((TextBox)dialog.FindName("PreviewBox")).Text.Should().BeEmpty();
        }
        finally { directory.Delete(true); }
        var empty = new FeedbackWindow(new("运行信息", "无日志", null)) { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            empty.Show(); Pump();
            var tabs = (TabControl)empty.FindName("FeedbackTabs");
            tabs.SelectedIndex.Should().Be(1);
            ((CheckBox)empty.FindName("SingleScreenshotChoice")).IsEnabled.Should().BeFalse();
            ((TextBlock)empty.FindName("SingleRecognitionText")).Text.Should().Contain("暂无识别记录");
            Save(empty, Path.Combine(output, $"{theme}-{night}-empty.png"));
            tabs.SelectedIndex = 2; Pump();
            ((ListBox)empty.FindName("PreviewMode")).SelectedIndex.Should().Be(1);
            ((ListBoxItem)empty.FindName("RecordsPreviewMode")).IsEnabled.Should().BeFalse();
            ((Button)empty.FindName("ExportButton")).Content.Should().Be("导出反馈包");
        }
        finally { empty.Close(); }
        var single = new FeedbackWindow(report with { Samples = [] }) { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            single.Show(); Pump();
            ((TabControl)single.FindName("FeedbackTabs")).SelectedIndex = 2; Pump();
            ((ListBox)single.FindName("PreviewMode")).SelectedIndex.Should().Be(0);
            ((Button)single.FindName("ExportButton")).Content.Should().Be("导出识别记录");
            ((TextBox)single.FindName("PreviewBox")).Text.Should().Contain("对局识别核对");
        }
        finally { single.Close(); }
        VerifyGuideButton(theme, night, output);
        VerifyAbout(theme, night, output);
        File.WriteAllText(Path.Combine(output, $"contrast-{theme}-{night}.json"), JsonSerializer.Serialize(contrast));
    }

    private static void VerifyGuideButton(GameShopTheme theme, bool night, string output)
    {
        var fixture = Directory.CreateTempSubdirectory("feedback-guide-");
        try
        {
            var portable = fixture.CreateSubdirectory("portable");
            var app = portable.CreateSubdirectory("app");
            File.WriteAllText(Path.Combine(portable.FullName, "update-layout.json"),
                """{"formatVersion":1,"executable":"app/HongxueCompanion.exe"}""");
            File.WriteAllText(Path.Combine(app.FullName, "HongxueCompanion.exe"), "fixture");
            var guide = Path.Combine(portable.FullName, "问题排查指南.md");
            File.WriteAllText(guide, "fixture");
            var flat = fixture.CreateSubdirectory("flat");

            ClickGuide(app.FullName, "explorer.exe", $"/select,\"{guide}\"", openingFails: false);
            ClickGuide(flat.FullName, flat.FullName, "", openingFails: false);
            ClickGuide(flat.FullName, flat.FullName, "", openingFails: true);

            void ClickGuide(string mainDirectory, string expectedFile, string expectedArguments, bool openingFails)
            {
                var opened = new List<ProcessStartInfo>();
                var prompts = new List<string>();
                var dialog = new FeedbackWindow(new("运行信息", "无日志", null), mainDirectory, startInfo =>
                {
                    opened.Add(startInfo);
                    if (openingFails) throw new Win32Exception(5);
                }, (_, message) => prompts.Add(message))
                { Opacity = 0, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
                try
                {
                    dialog.Show(); Pump();
                    ((Button)dialog.FindName("GuideButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var startInfo = opened.Should().ContainSingle().Subject;
                    startInfo.FileName.Should().Be(expectedFile);
                    startInfo.Arguments.Should().Be(expectedArguments);
                    startInfo.UseShellExecute.Should().BeTrue();
                    prompts.Should().Equal("把问题排查指南发给任意AI，让AI帮你描述");
                    if (openingFails)
                    {
                        ((TextBlock)dialog.FindName("StatusText")).Text.Should().Contain("请手动打开目录").And.Contain(mainDirectory);
                        Pump();
                        Save(dialog, Path.Combine(output, $"{theme}-{night}-guide-error.png"));
                    }
                }
                finally { dialog.Close(); }
            }
        }
        finally { fixture.Delete(true); }
    }

    private static void VerifyGameControls(SidePanelWindow panel, GameShopTheme theme, bool night, string output)
    {
        panel.SettingsCategoryList.SelectedIndex = 0;
        panel.SettingsScroll.ScrollToTop();
        Pump();
        var radius = new CornerRadius(theme == GameShopTheme.Ursus ? 2 : 5);
        Assert.Equal(radius, panel.FindResource("ControlSmallCornerRadius"));
        Assert.Equal(new CornerRadius(0), panel.FindResource("AvatarCornerRadius"));
        Assert.Equal(new CornerRadius(0), panel.FindResource("AvatarSmallCornerRadius"));
        var toggle = panel.AutomaticThemeToggle;
        Assert.Equal(radius, Assert.IsType<Border>(toggle.Template.FindName("knob", toggle)).CornerRadius);
        foreach (ListBoxItem item in panel.GameThemeSelector.Items)
            Assert.Equal(radius, Assert.IsType<Border>(item.Template.FindName("radio", item)).CornerRadius);
        var match = new ToggleButton { Style = (Style)panel.FindResource("MatchModeToggle") };
        match.ApplyTemplate();
        Assert.Equal(radius, Assert.IsType<Border>(VisualTreeHelper.GetChild(match, 0)).CornerRadius);
        Save(panel, Path.Combine(output, $"{theme}-{night}-game.png"));
    }

    private static void VerifyAbout(GameShopTheme theme, bool night, string output)
    {
        var directory = Path.Combine(Path.GetTempPath(), "feedback-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var calculator = new CovenantCalculator([], [], new Dictionary<string, string>());
        var opened = new List<ProcessStartInfo>();
        var confirmations = 0;
        var panel = new SidePanelWindow(new(), new(), new(), new(), new(), new(),
            new(new LineupStore(Path.Combine(directory, "lineups"), calculator.EquipmentRules), calculator),
            new(calculator.EquipmentRules, Path.Combine(directory, "share")), [], [], [], new SettingsManager(directory), theme, new(),
            appearance: new() { Theme = theme, Night = { [theme] = night } })
        {
            Opacity = 0, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000, Width = 300, Height = 600,
            GuideDirectory = directory, OpenGuide = opened.Add, ConfirmOnlineGuide = _ => ++confirmations == 2,
            ReadOverlayWindow = () => new(false, true, 5, 10, 640, 480, 1, "游戏失焦", 1, 0, 2)
        };
        try
        {
            panel.Show(); ThemeManager.Apply(theme, night); Pump();
            ((Button)panel.FindName("SettingsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var settings = (Border)panel.FindName("SettingsPanel");
            Wait(() => settings.Opacity >= .9999 && settings.RenderTransform is TranslateTransform transform && Math.Abs(transform.X) < .01);
            settings.BeginAnimation(UIElement.OpacityProperty, null); settings.Opacity = 1;
            var move = (TranslateTransform)settings.RenderTransform;
            move.BeginAnimation(TranslateTransform.XProperty, null); move.X = 0;
            VerifyGameControls(panel, theme, night, output);
            ((TabControl)panel.FindName("SettingsCategoryList")).SelectedIndex = 3;
            var about = (FrameworkElement)panel.FindName("AboutSettingsPage");
            about.BringIntoView(); Pump();
            ((FrameworkElement)panel.FindName("FeedbackButton")).BringIntoView(); Pump();
            var title = (TextBlock)panel.FindName("FeedbackTitle");
            var rows = (StackPanel)((DockPanel)((StackPanel)title.Parent).Parent).Parent;
            var locate = panel.LocateGuideButton;
            Assert.True(locate.IsDescendantOf(rows));
            Assert.Equal("定位指南", locate.Content);
            Assert.Equal("AI 问题排查指南", panel.GuideTitle.Text);
            Assert.Same(panel.FeedbackButton.Style, locate.Style);
            var subtitle = (TextBlock)((StackPanel)panel.GuideTitle.Parent).Children[1];
            Assert.Equal("把指南文件与反馈包发给任意 AI，可快速定位原因并生成报告。", subtitle.Text);
            var background = Composite(((SolidColorBrush)((Border)rows.Parent).Background).Color,
                ((SolidColorBrush)panel.FindResource("PanelBackgroundBrush")).Color);
            foreach (var foreground in new[] { title.Foreground, panel.GuideTitle.Foreground, subtitle.Foreground, locate.Foreground })
                Ratio(((SolidColorBrush)foreground).Color, background).Should().BeGreaterThanOrEqualTo(4.5);
            var link = (System.Windows.Documents.Hyperlink)panel.FindName("QqGroupLink");
            link.NavigateUri.Scheme.Should().Be("mqqapi");
            link.NavigateUri.Query.Should().Contain("uin=1104531618").And.Contain("card_type=group");
            var group = (TextBlock)link.Parent;
            panel.SettingsScroll.ScrollToEnd(); Pump();
            var project = (TextBlock)panel.FindName("ProjectAddressText");
            group.TranslatePoint(new Point(), about).Y.Should().BeGreaterThan(project.TranslatePoint(new Point(), about).Y);
            Save(panel, Path.Combine(output, $"{theme}-{night}-about.png"));
            locate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Empty(opened);
            locate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var online = Assert.Single(opened);
            Assert.True(online.UseShellExecute);
            Assert.Equal("https://github.com/bingyunhe/hongxue-stronghold-companion/blob/main/docs/问题排查指南.md",
                Uri.UnescapeDataString(online.FileName));
            var guide = Path.Combine(directory, "问题排查指南.md");
            File.WriteAllText(guide, "fixture");
            locate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(2, confirmations);
            Assert.Equal("explorer.exe", opened[1].FileName);
            Assert.Equal($"/select,\"{guide}\"", opened[1].Arguments);
            Assert.Contains("问题排查指南", panel.ToastText.Text);
            panel.FindName("RecognitionFeedbackButton").Should().BeNull();
            {
                var button = (Button)panel.FindName("FeedbackButton");
                button.IsDescendantOf(about).Should().BeTrue();
                panel.InitPassiveCapture(true);
                var passive = new PassiveStatus(CaptureState.Pc, 0, null, null, ViewOwnership.Unknown) { DataTimedOut = true };
                panel.ShowPassiveCaptureStatus(passive);
                Exception? error = null;
                var closed = false;
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
                timer.Tick += (_, _) =>
                {
                    var feedback = Application.Current.Windows.OfType<FeedbackWindow>().SingleOrDefault();
                    if (feedback is null || !feedback.IsLoaded) return;
                    timer.Stop();
                    feedback.Opacity = 0; feedback.ShowActivated = false;
                    try
                    {
                        var report = FeedbackReport.Prepare();
                        var hasRecords = report.Samples.Length > 0 || report.Recognition is not null;
                        ((TabControl)feedback.FindName("FeedbackTabs")).SelectedIndex.Should().Be(hasRecords ? 0 : 1);
                        ((Button)panel.FindName("FeedbackButton")).IsEnabled.Should().BeFalse();
                        feedback.FeedbackTabs.SelectedIndex = 2;
                        feedback.PreviewBox.Text.Should().Contain("覆盖层状态").And.Contain("游戏失焦").And.Contain("敌人路线条数：2");
                        feedback.PreviewBox.Text.Should().Contain("旁路监听状态：开（Pc）").And.Contain(passive.Summary);
                    }
                    catch (Exception ex) { error = ex; }
                    finally { feedback.Close(); closed = true; }
                };
                timer.Start();
                try
                {
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Wait(() => closed && button.IsEnabled);
                }
                finally { timer.Stop(); }
                if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
            }
        }
        finally { panel.Close(); Directory.Delete(directory, true); }
    }

    private static void Wait(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException("Feedback UI did not reach the expected state");
            Pump(); Thread.Sleep(5);
        }
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static void Save(Window window, string path, int dpi = 96)
    {
        var root = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * dpi / 96),
            (int)Math.Ceiling(root.ActualHeight * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen()) context.DrawRectangle(window.Background, null, new Rect(root.RenderSize));
        bitmap.Render(visual); bitmap.Render(root);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path); encoder.Save(stream);
    }
    private static Color Composite(Color top, Color bottom) => Color.FromRgb(
        (byte)Math.Round(top.R * top.A / 255.0 + bottom.R * (1 - top.A / 255.0)),
        (byte)Math.Round(top.G * top.A / 255.0 + bottom.G * (1 - top.A / 255.0)),
        (byte)Math.Round(top.B * top.A / 255.0 + bottom.B * (1 - top.A / 255.0)));
    private static double Ratio(Color a, Color b)
    {
        static double Channel(byte value) { var n = value / 255.0; return n <= .04045 ? n / 12.92 : Math.Pow((n + .055) / 1.055, 2.4); }
        static double Luminance(Color color) => .2126 * Channel(color.R) + .7152 * Channel(color.G) + .0722 * Channel(color.B);
        var x = Luminance(a); var y = Luminance(b);
        return (Math.Max(x, y) + .05) / (Math.Min(x, y) + .05);
    }
}
