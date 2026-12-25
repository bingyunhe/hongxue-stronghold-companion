using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Threading;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using static HongxueCompanion.Tests.Views.UpdateHistoryViewTests;

namespace HongxueCompanion.Tests.Views;

[Collection("WPF")]
public sealed class FocusVisualStyleTests(WpfTestHost ui)
{
    [Fact]
    public Task SidebarPagesAndSettings() => ui.RunAsync(() =>
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var folder = Directory.CreateTempSubdirectory("focus-visual-").FullName;
        var calculator = new CovenantCalculator([], [], new Dictionary<string, string>());
        var panel = new SidePanelWindow(new(), new(), new(), new(), new(), new(),
            new(new LineupStore(Path.Combine(folder, "lineups"), calculator.EquipmentRules), calculator),
            new(calculator.EquipmentRules, Path.Combine(folder, "share")), [], [], [], new SettingsManager(folder),
            GameShopTheme.Terminal, new SidePanelPositionSettings { FreeMovement = true })
        { Width = 376, Height = 600, ShowActivated = false, ShowInTaskbar = false, Opacity = 0, Left = -20000, Top = -20000 };
        try
        {
            panel.Show();
            var checkedElements = new HashSet<DependencyObject>();
            void CheckPages(Selector pages, int count)
            {
                for (var i = 0; i < count; i++)
                {
                    pages.SelectedIndex = i;
                    CheckTree(panel, checkedElements);
                }
            }

            panel.MainTabs.SelectedItem = panel.CodexTab;
            CheckPages(panel.CodexSegment, panel.CodexSegment.Items.Count);
            panel.MainTabs.SelectedIndex = 1;
            var trackingPages = panel.TrackingView.TrackingPageList;
            CheckPages(trackingPages, trackingPages.Items.Count);
            panel.MainTabs.SelectedItem = panel.LineupsTab;
            CheckPages(panel.LineupsSegment, 2); // Selecting the online catalogue would start a network request.
            panel.MainTabs.SelectedItem = panel.RunInfoTab;
            CheckTree(panel, checkedElements);
            panel.MainTabs.SelectedItem = panel.HistoryTab;
            CheckTree(panel, checkedElements);
            panel.SettingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(panel.SettingsPanel.IsVisible);
            CheckPages(panel.SettingsCategoryList, panel.SettingsCategoryList.Items.Count);

            Assert.Contains(panel.MainTabs, checkedElements);
            Assert.All(panel.MainTabs.Items.Cast<TabItem>(), tab => Assert.Contains(tab, checkedElements));
            Assert.Contains(panel.ProjectAddressLink, checkedElements);
            foreach (Control control in new Control[] { panel.SettingsButton, panel.AutomaticThemeToggle,
                         panel.UiScaleTargetSelector, panel.UiScaleSlider })
            {
                Assert.Contains(control, checkedElements);
                Assert.True(control.Focusable && control.IsTabStop, control.Name);
            }
        }
        finally
        {
            panel.Close();
            Directory.Delete(folder, true);
        }
    }, nameof(SidebarPagesAndSettings));

    [Fact]
    public Task ImplicitStylesCoverUnstyledControls() => ui.RunAsync(() =>
    {
        var link = new Hyperlink(new Run("Link"));
        var delayedSection = new Expander { Visibility = Visibility.Collapsed };
        var host = new StackPanel
        {
            Children =
            {
                new Button(), new ToggleButton(), new CheckBox(), new RadioButton(), new Slider(), new Expander(),
                new ListBox(), new ListBoxItem(), new TabControl(), new TabItem(), new ComboBox(), new ComboBoxItem(),
                new MenuItem(), new ScrollViewer(), new TextBlock(link), delayedSection
            }
        };
        var window = new Window { Content = host, Width = 376, Height = 600, ShowActivated = false,
            ShowInTaskbar = false, Opacity = 0, Left = -20000, Top = -20000 };
        try
        {
            window.Show();
            var checkedElements = new HashSet<DependencyObject>();
            CheckTree(window, checkedElements);
            Assert.Contains(link, checkedElements);
            Assert.Contains(checkedElements, element => element is ToggleButton { TemplatedParent: Expander });
            delayedSection.Visibility = Visibility.Visible;
            CheckTree(window, checkedElements);
            Assert.Contains(checkedElements, element => element is ToggleButton toggle && toggle.TemplatedParent == delayedSection);
        }
        finally { window.Close(); }
    }, nameof(ImplicitStylesCoverUnstyledControls));

    private static void CheckTree(Window window, HashSet<DependencyObject> checkedElements)
    {
        window.UpdateLayout();
        Pump();
        foreach (var element in Descendants<FrameworkElement>(window))
        {
            if (element is ButtonBase or TabControl or TabItem or ListBox or ListBoxItem or ComboBox
                or Slider or Expander or ScrollViewer or MenuItem or TextBox or PasswordBox)
            {
                Assert.True(element.FocusVisualStyle is null,
                    $"{element.GetType().Name} {element.Name} in {element.TemplatedParent?.GetType().Name} has a focus visual.");
                checkedElements.Add(element);
            }
            // Hyperlinks belong to the text content, outside the visual tree.
            if (element is not TextBlock text) continue;
            foreach (var link in text.Inlines.OfType<Hyperlink>())
            {
                Assert.Null(link.FocusVisualStyle);
                checkedElements.Add(link);
            }
        }
    }
}
