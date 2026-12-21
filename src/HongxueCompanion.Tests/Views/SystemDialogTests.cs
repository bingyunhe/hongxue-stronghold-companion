using System.Windows;
using System.Windows.Controls;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Models;
using static HongxueCompanion.Tests.Views.UpdateHistoryViewTests;

namespace HongxueCompanion.Tests.Views;

[Collection("WPF")]
public sealed class SystemDialogTests(WpfTestHost ui)
{
    [Fact]
    public Task UpdateAndTray() => ui.RunAsync(UpdateAndTrayTests.Verify, nameof(UpdateAndTray));

    [Fact]
    public Task GameConnection() => ui.RunAsync(EmulatorFixViewTests.VerifyConnectionLayout, nameof(GameConnection));

    [Theory]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    [InlineData(GameShopTheme.Terminal, true)]
    [InlineData(GameShopTheme.Ursus, false)]
    public Task Feedback(GameShopTheme theme, bool night) =>
        ui.RunAsync(() => FeedbackViewTests.Verify(theme, night), $"Feedback-{theme}-{night}");

    [Theory]
    [InlineData(GameShopTheme.Closure, false)]
    [InlineData(GameShopTheme.Closure, true)]
    [InlineData(GameShopTheme.Terminal, true)]
    [InlineData(GameShopTheme.Ursus, false)]
    public Task ShareLink(GameShopTheme theme, bool night) =>
        ui.RunAsync(() => ProjectSharingViewTests.VerifyShareLinks(theme, night), $"ShareLink-{theme}-{night}");

    [Fact]
    public Task SimplePickerScrollAndSearch() => ui.RunAsync(() =>
    {
        var items = Enumerable.Range(1, 80).Select(i => new SimplePickerDialog.PickerItem(i.ToString(), $"装备 {i}", null));
        var picker = new SimplePickerDialog("选择装备", items, null, "搜索装备")
            { Opacity = 0, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
        try
        {
            picker.Show();
            Pump();
            var list = picker.ItemsList;
            var scroll = Assert.IsType<ScrollViewer>(list.Template.FindName("PART_ScrollViewer", list));
            Assert.Same(picker.FindResource("SidePanelScrollViewer"), scroll.Style);
            Assert.True(scroll.CanContentScroll && VirtualizingPanel.GetIsVirtualizing(list));
            Assert.True(scroll.ScrollableHeight > 0);
            scroll.ScrollToEnd();
            Pump();
            var last = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(79));
            Assert.Equal("装备 80", Assert.IsType<SimplePickerDialog.PickerItem>(last.Content).Display);
            Assert.Null(list.ItemContainerGenerator.ContainerFromIndex(0));
            picker.SearchBox.Text = "80";
            Pump();
            Assert.Single(list.Items);
            Assert.Equal(0, scroll.VerticalOffset);
            Assert.Equal("80", Assert.IsType<SimplePickerDialog.PickerItem>(list.Items[0]).Key);
        }
        finally { picker.Close(); }
    }, nameof(SimplePickerScrollAndSearch));
}
