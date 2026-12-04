using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using HongxueCompanion.App.Controls;
using HongxueCompanion.App.Views;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.ViewModels;

namespace HongxueCompanion.Tests.Views;

public partial class ThemeAndHighlightTests
{
    [Fact]
    public Task Catalogs_DeferTrackingAndBansUntilVisible() => ui.RunAsync(() =>
    {
        Operator[] operators = [new() { Name = "甲", Tier = 1 }, new() { Name = "乙", Tier = 1 }];
        Equipment[] equipment = [new() { Name = "装备甲", Tier = 1 }, new() { Name = "装备乙", Tier = 1 }];
        var operatorVm = new OperatorBrowseViewModel();
        operatorVm.LoadOperators([.. operators]);
        var equipmentVm = new EquipmentBrowseViewModel();
        equipmentVm.LoadEquipment([.. equipment], [], [], new Dictionary<string, string>());
        var tracking = new TrackingViewModel();
        tracking.AddTracking(operators[0].Name, TrackingType.Operator);
        tracking.AddTracking(equipment[0].Name, TrackingType.Equipment);
        var bans = new BanViewModel();
        bans.ToggleBan(operators[0].Name);
        var operatorChecks = 0;
        var banChecks = 0;
        var equipmentChecks = 0;
        var operatorView = new OperatorBrowseView
        {
            DataContext = operatorVm,
            IsTrackedCheck = name => { operatorChecks++; return tracking.IsTracked(name); },
            IsBannedCheck = name => { banChecks++; return bans.IsBanned(name); }
        };
        var equipmentView = new EquipmentBrowseView
        {
            DataContext = equipmentVm,
            IsTrackedCheck = name => { equipmentChecks++; return tracking.IsTracked(name); }
        };
        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.Children.Add(operatorView);
        root.Children.Add(equipmentView);
        Grid.SetColumn(equipmentView, 1);
        var host = ShowRefreshTestWindow(root, 720);
        var list = (ItemsControl)operatorView.FindName("OperatorListControl");
        var opCards = RefreshTestChildren<OperatorCard>(operatorView).ToDictionary(card => ((Operator)card.DataContext).Name);
        var gearCells = RefreshTestChildren<EquipmentCell>(equipmentView).ToDictionary(cell => ((Equipment)cell.DataContext).Name);
        Assert.True(opCards["甲"].IsTracked);
        Assert.True(opCards["甲"].IsBanned);
        Assert.True(gearCells["装备甲"].IsTracked);

        root.Visibility = Visibility.Collapsed;
        var previousRows = list.ItemsSource;
        operatorChecks = banChecks = equipmentChecks = 0;
        tracking.RemoveTracking("甲");
        tracking.RemoveTracking("装备甲");
        bans.ToggleBan("甲");
        operatorView.RefreshTrackingStates();
        operatorView.RefreshBannedStates();
        equipmentView.RefreshTrackingStates();
        tracking.AddTracking("乙", TrackingType.Operator);
        tracking.AddTracking("装备乙", TrackingType.Equipment);
        bans.ToggleBan("乙");
        operatorView.RefreshTrackingStates();
        operatorView.RefreshBannedStates();
        equipmentView.RefreshTrackingStates();
        Assert.Equal((0, 0, 0), (operatorChecks, banChecks, equipmentChecks));
        Assert.True(opCards["甲"].IsTracked);
        Assert.True(opCards["甲"].IsBanned);
        Assert.True(gearCells["装备甲"].IsTracked);

        root.Visibility = Visibility.Visible;
        Assert.Equal((2, 2, 2), (operatorChecks, banChecks, equipmentChecks));
        Assert.False(opCards["甲"].IsTracked);
        Assert.False(opCards["甲"].IsBanned);
        Assert.False(gearCells["装备甲"].IsTracked);
        Assert.True(opCards["乙"].IsTracked);
        Assert.True(opCards["乙"].IsBanned);
        Assert.True(gearCells["装备乙"].IsTracked);

        root.Visibility = Visibility.Collapsed;
        operatorVm.NotifyBansChanged();
        operatorVm.NotifyBansChanged();
        Assert.Same(previousRows, list.ItemsSource);
        root.Visibility = Visibility.Visible;
        PumpRefreshTestWindow(host);
        Assert.NotSame(previousRows, list.ItemsSource);
        Assert.All(opCards.Values, card => Assert.False(card.IsLoaded));

        operatorChecks = banChecks = equipmentChecks = 0;
        operatorView.RefreshTrackingStates();
        operatorView.RefreshBannedStates();
        equipmentView.RefreshTrackingStates();
        Assert.Equal((2, 2, 2), (operatorChecks, banChecks, equipmentChecks));

        equipmentVm.SearchText = "装备乙";
        PumpRefreshTestWindow(host);
        Assert.False(gearCells["装备甲"].IsLoaded);
        equipmentChecks = 0;
        equipmentView.RefreshTrackingStates();
        Assert.Equal(1, equipmentChecks);
    }, nameof(Catalogs_DeferTrackingAndBansUntilVisible));

    [Fact]
    public Task TrackingSummary_RefreshesOnceWithLatestHiddenChanges() => ui.RunAsync(() =>
    {
        var vm = new TrackingViewModel();
        vm.AddTracking("干员甲", TrackingType.Operator);
        vm.AddTracking("装备甲", TrackingType.Equipment);
        var view = new TrackingView { DataContext = vm };
        var host = ShowRefreshTestWindow(view, 360);
        var equipment = (ItemsControl)view.FindName("EquipmentCells");
        var progress = (TextBlock)view.FindName("ProgressSummary");
        Assert.Equal("待完成 2 · 已完成 0", progress.Text);
        var initialItems = equipment.ItemsSource;
        var changes = 0;
        var source = DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty, typeof(ItemsControl));
        EventHandler onChanged = (_, _) => changes++;
        source.AddValueChanged(equipment, onChanged);
        try
        {
            view.Visibility = Visibility.Collapsed;
            vm.RemoveTracking("干员甲");
            vm.RemoveTracking("装备甲");
            vm.AddTracking("装备乙", TrackingType.Equipment);
            vm.AddTracking("干员乙", TrackingType.Operator);
            vm.ToggleAcquired("干员乙");
            Assert.Equal(0, changes);
            Assert.Same(initialItems, equipment.ItemsSource);
            Assert.Equal("待完成 2 · 已完成 0", progress.Text);

            view.Visibility = Visibility.Visible;
            PumpRefreshTestWindow(host);
            Assert.Equal(1, changes);
            Assert.Equal("装备乙", Assert.Single(equipment.Items.Cast<TrackingEntry>()).Name);
            Assert.Equal("待完成 1 · 已完成 1", progress.Text);
            view.Visibility = Visibility.Collapsed;
            view.Visibility = Visibility.Visible;
            Assert.Equal(1, changes);
        }
        finally { source.RemoveValueChanged(equipment, onChanged); }
    }, nameof(TrackingSummary_RefreshesOnceWithLatestHiddenChanges));

    private static Window ShowRefreshTestWindow(FrameworkElement content, double width, double height = 650)
    {
        var window = new Window { Content = content, Width = width, Height = height, WindowStyle = WindowStyle.None,
            ShowActivated = false, ShowInTaskbar = false, Opacity = 0, Left = -20000, Top = -20000 };
        window.Show();
        PumpRefreshTestWindow(window);
        return window;
    }

    private static void PumpRefreshTestWindow(Window window)
    {
        window.UpdateLayout();
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static IEnumerable<T> RefreshTestChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var descendant in RefreshTestChildren<T>(child)) yield return descendant;
        }
    }
}
