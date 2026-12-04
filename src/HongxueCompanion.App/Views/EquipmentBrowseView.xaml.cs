// Modified for ASP Assistant Arknights on 2026-11-12; see NOTICE.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HongxueCompanion.App.Controls;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.ViewModels;

namespace HongxueCompanion.App.Views;

public partial class EquipmentBrowseView : UserControl
{
    public event Action<string, TrackingType>? TrackingRequested;
    public event Action<string>? UntrackingRequested;
    public Func<string, bool>? IsTrackedCheck { get; set; }
    private readonly HashSet<EquipmentCell> _activeCells = [];
    private bool _trackingDirty;

    public EquipmentBrowseView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && _trackingDirty) RefreshTrackingStates();
        };
    }

    private void OnViewDataContextChanged(object sender, DependencyPropertyChangedEventArgs e) { }

    private void OnCollapseFiltersClicked(object sender, RoutedEventArgs e) => FilterToggle.IsChecked = false;

    private void OnResetFiltersClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is EquipmentBrowseViewModel vm) vm.ResetFilters();
    }

    private void OnEquipmentTrackingToggled(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is EquipmentCell card && card.DataContext is Equipment eq)
        {
            if (card.IsTracked)
                TrackingRequested?.Invoke(eq.Name, TrackingType.Equipment);
            else
                UntrackingRequested?.Invoke(eq.Name);
        }
    }

    private void OnCellLoaded(object sender, RoutedEventArgs e) => _activeCells.Add((EquipmentCell)sender);
    private void OnCellUnloaded(object sender, RoutedEventArgs e) => _activeCells.Remove((EquipmentCell)sender);

    public void RefreshTrackingStates()
    {
        _trackingDirty = !IsVisible;
        if (_trackingDirty || IsTrackedCheck is null) return;

        foreach (var cell in _activeCells)
            if (cell.DataContext is Equipment eq)
                cell.RefreshTrackedState(IsTrackedCheck(eq.Name));
    }
}
