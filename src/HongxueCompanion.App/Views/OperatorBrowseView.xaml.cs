// Modified for ASP Assistant Arknights on 2026-11-13; see NOTICE.
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using HongxueCompanion.App.Controls;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.ViewModels;

namespace HongxueCompanion.App.Views;

public sealed record CatalogTier(int Name, int ItemCount);
public sealed record CatalogRow(int Columns, Operator[] Operators);

public partial class OperatorBrowseView : UserControl
{
    public event Action<string, TrackingType>? TrackingRequested;
    public event Action<string>? UntrackingRequested;
    public event Action<string, bool>? BanToggleRequested;
    public Func<string, bool>? IsTrackedCheck { get; set; }

    public Func<string, bool>? IsBannedCheck { get; set; }
    public Func<string, bool>? IsCovenantBannedCheck { get; set; }
    public event Action? ManageCustomOperatorsRequested;

    public event Action? RecognizeCustomRequested;
    public event Action<Operator, FrameworkElement>? CarryRequested;
    public event Action? CarryAdviceRequested;
    internal event Action<OperatorFilterSections, Button>? FilterSectionsChanged;
    private readonly HashSet<OperatorCard> _activeCards = [];
    private bool _trackingDirty;
    private bool _bannedDirty;
    private bool _rowsDirty;
    private OperatorFilterSections _filterSections = new();
    private void OnCarryAdvice(object sender, RoutedEventArgs e) => CarryAdviceRequested?.Invoke();
    private void OnRecognizeCustom(object sender, RoutedEventArgs e) => RecognizeCustomRequested?.Invoke();
    internal void ToggleCarry(Operator op, FrameworkElement anchor) => CarryRequested?.Invoke(op, anchor);

    private void OnManageCustomOperators(object sender, RoutedEventArgs e) => ManageCustomOperatorsRequested?.Invoke();

    public OperatorBrowseView()
    {
        InitializeComponent();
        RestoreFilterSections(_filterSections);
        DataContextChanged += OnViewDataContextChanged;
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) return;
            if (_rowsDirty) RebuildRows();
            RefreshCardStates();
        };
        SizeChanged += (_, args) => LayoutLabel.Visibility = args.NewSize.Width < 320 ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void RestoreFilterSections(OperatorFilterSections sections)
    {
        _filterSections = sections;
        SetFilterSection(TraitFilterToggle, TraitFilterChips, "词条", sections.TraitCollapsed);
        SetFilterSection(TimingFilterToggle, TimingFilterChips, "触发时机", sections.TimingCollapsed);
    }

    private static void SetFilterSection(Button button, ItemsControl chips, string title, bool collapsed)
    {
        chips.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        button.Content = collapsed ? "▸" : "▾";
        var action = (collapsed ? "展开" : "收起") + title;
        button.ToolTip = action;
        AutomationProperties.SetName(button, action);
    }

    private void OnFilterSectionToggle(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        RestoreFilterSections(button == TraitFilterToggle
            ? _filterSections with { TraitCollapsed = !_filterSections.TraitCollapsed }
            : _filterSections with { TimingCollapsed = !_filterSections.TimingCollapsed });
        FilterSectionsChanged?.Invoke(_filterSections, button);
    }

    private void OnViewDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is OperatorBrowseViewModel old)
        {
            PropertyChangedEventManager.RemoveHandler(old, OnFiltered, nameof(old.MatchedCount));
            PropertyChangedEventManager.RemoveHandler(old, OnFiltered, nameof(old.SelectedOperatorSource));
            PropertyChangedEventManager.RemoveHandler(old, OnFiltered, nameof(old.MergeCustomOperators));
        }
        if (e.NewValue is OperatorBrowseViewModel vm)
        {
            PropertyChangedEventManager.AddHandler(vm, OnFiltered, nameof(vm.MatchedCount));
            PropertyChangedEventManager.AddHandler(vm, OnFiltered, nameof(vm.SelectedOperatorSource));
            PropertyChangedEventManager.AddHandler(vm, OnFiltered, nameof(vm.MergeCustomOperators));
            AvailabilityFilterList.SelectedIndex = vm.SelectedAvailabilityFilter switch
            {
                AvailabilityFilter.Available => 1,
                AvailabilityFilter.Unavailable => 2,
                _ => 0
            };
        }
        RebuildRows();
    }

    private int _columns = 1;

    private void OnFiltered(object? sender, PropertyChangedEventArgs e) => RebuildRows();

    private void RebuildRows()
    {
        _rowsDirty = !IsVisible;
        if (_rowsDirty) return;

        var rows = new List<object>();
        if (DataContext is OperatorBrowseViewModel vm)
        {
            if (vm.SelectedOperatorSource == OperatorSourceFilter.Custom && vm.IncludeUnselectedCustom)
            {
                var ordered = vm.FilteredOperators.OrderByDescending(op => op.IsSelectedCustom).ThenBy(op => op.Tier);
                foreach (var operators in ordered.Chunk(_columns))
                    rows.Add(new CatalogRow(_columns, operators));
            }
            else
                foreach (var tier in vm.FilteredOperators.GroupBy(op => op.Tier).OrderBy(group => group.Key))
                {
                    if (vm.SelectedOperatorSource != OperatorSourceFilter.Custom)
                        rows.Add(new CatalogTier(tier.Key, tier.Count()));
                    foreach (var operators in tier.Chunk(_columns))
                        rows.Add(new CatalogRow(_columns, operators));
                }
        }
        OperatorListControl.ItemsSource = rows;
    }

    private void OnCycleLayout(object sender, RoutedEventArgs e)
    {
        var scroll = FindVisualChildren<ScrollViewer>(OperatorListControl).FirstOrDefault();
        OperatorCard? anchorCard = null;
        if (scroll is { VerticalOffset: > 0 })
            anchorCard = FindVisualChildren<OperatorCard>(scroll).FirstOrDefault(card =>
            {
                var y = card.TranslatePoint(new Point(), scroll).Y;
                return y + card.ActualHeight > 0 && y < scroll.ViewportHeight;
            });
        var anchor = anchorCard?.DataContext as Operator;
        var anchorY = anchorCard?.TranslatePoint(new Point(), scroll).Y ?? 0;
        _columns = _columns % 3 + 1;
        var (current, next) = _columns switch { 2 => ("双列", "紧凑"), 3 => ("紧凑", "单列"), _ => ("单列", "双列") };
        LayoutLabel.Text = current;
        LayoutLines.Data = _columns switch
        {
            2 => Geometry.Parse("M6.5,1 V10"),
            3 => Geometry.Parse("M4.5,1 V10 M8.5,1 V10"),
            _ => null
        };
        LayoutButton.ToolTip = $"当前{current}，点击切换到{next}";
        AutomationProperties.SetName(LayoutButton, $"干员排列，当前{current}");
        RebuildRows();
        if (anchor is null) return;
        var target = OperatorListControl.Items.OfType<CatalogRow>().First(row => row.Operators.Contains(anchor));
        var index = OperatorListControl.Items.IndexOf(target);
        FindVisualChildren<VirtualizingStackPanel>(OperatorListControl).First().BringIndexIntoViewPublic(index);
        OperatorListControl.UpdateLayout();
        if (OperatorListControl.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement row && scroll != null)
            scroll.ScrollToVerticalOffset(scroll.VerticalOffset + row.TranslatePoint(new Point(), scroll).Y - anchorY);
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T t) yield return t;
            foreach (var descendant in FindVisualChildren<T>(child))
                yield return descendant;
        }
    }

    private void OnOperatorBanToggled(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is OperatorCard card && card.DataContext is Operator op)
            BanToggleRequested?.Invoke(op.Name, card.IsBanned);
    }

    private void OnOperatorTrackingToggled(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is OperatorCard card && card.DataContext is Operator op)
        {
            if (card.IsTracked)
                TrackingRequested?.Invoke(op.Name, TrackingType.Operator);
            else
                UntrackingRequested?.Invoke(op.Name);
        }
    }

    private void OnCardLoaded(object sender, RoutedEventArgs e) => _activeCards.Add((OperatorCard)sender);
    private void OnCardUnloaded(object sender, RoutedEventArgs e) => _activeCards.Remove((OperatorCard)sender);

    public void RefreshTrackingStates()
    {
        _trackingDirty = true;
        if (IsVisible) RefreshCardStates();
    }

    public void RefreshBannedStates()
    {
        _bannedDirty = true;
        if (IsVisible) RefreshCardStates();
    }

    private void RefreshCardStates()
    {
        var checkTracked = _trackingDirty ? IsTrackedCheck : null;
        var checkBanned = _bannedDirty ? IsBannedCheck : null;
        _trackingDirty = _bannedDirty = false;
        if (checkTracked is null && checkBanned is null) return;

        foreach (var card in _activeCards)
        {
            if (card.DataContext is not Operator op) continue;
            if (checkTracked is not null) card.RefreshTrackedState(checkTracked(op.Name));
            if (checkBanned is not null) card.RefreshBannedState(checkBanned(op.Name));
        }
    }

    private void OnAvailabilityFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is not OperatorBrowseViewModel vm) return;
        vm.SelectedAvailabilityFilter = AvailabilityFilterList.SelectedIndex switch
        {
            1 => Core.ViewModels.AvailabilityFilter.Available,
            2 => Core.ViewModels.AvailabilityFilter.Unavailable,
            _ => Core.ViewModels.AvailabilityFilter.All
        };
    }


    private void OnCollapseFiltersClicked(object sender, RoutedEventArgs e) => FilterToggle.IsChecked = false;

    /// <summary>重置: every chip, the availability switch, search and 任一/全部 back to the defaults.</summary>
    private void OnResetFiltersClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is not OperatorBrowseViewModel vm) return;
        AvailabilityFilterList.SelectedIndex = 0;
        vm.ResetFilters();
    }
}
