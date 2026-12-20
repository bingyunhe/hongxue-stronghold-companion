// Modified for ASP Assistant Arknights on 2026-11-12; see NOTICE.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HongxueCompanion.App.Controls;
using HongxueCompanion.Core.ViewModels;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.App.Views;

/// <summary>规划 tab. All state lives in <see cref="LineupPlannerViewModel"/>.</summary>
public partial class LineupPlannerView : UserControl
{
    public LineupPlannerView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => SyncActive();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is LineupPlannerViewModel old) old.RouteStageFocusRequested -= OnRouteStageFocus;
            if (e.NewValue is LineupPlannerViewModel vm) vm.RouteStageFocusRequested += OnRouteStageFocus;
            SyncActive();
        };
    }

    private void OnOperatorDetailsOpening(object sender, ToolTipEventArgs e)
    {
        e.Handled = true;
        var target = (FrameworkElement)sender;
        if (target.Tag is { } op)
            ((HoverDetails)target.ToolTip).Open(target, op, (DataTemplate)FindResource("PlannerOperatorDetails"));
    }

    private void OnCovenantDetailsOpening(object sender, ToolTipEventArgs e)
    {
        e.Handled = true;
        var target = (FrameworkElement)sender;
        if (target.DataContext is PlannerCovenantItem item)
            ((HoverDetails)target.ToolTip).Open(target, item, (DataTemplate)FindResource("ScrollableCovenantDetails"));
    }

    /// <summary>Stepper click: scroll the opened stage card to the top of the results.</summary>
    private void OnRouteStageFocus(RouteStageItem stage)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (RouteStagesList.ItemContainerGenerator.ContainerFromItem(stage) is FrameworkElement container)
                container.BringIntoView(new Rect(0, 0, container.ActualWidth, Math.Min(container.ActualHeight, 400)));
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private LineupPlannerViewModel? Vm => DataContext as LineupPlannerViewModel;

    /// <summary>Only search while the tab is on screen; changes made elsewhere are applied on return.</summary>
    private void SyncActive()
    {
        if (Vm is { } vm) vm.IsActive = IsVisible;
    }

    private void OnLockSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (Vm is not { } vm) return;
        switch (e.Key)
        {
            case Key.Enter:
                var query = ((TextBox)sender).Text;
                if (!string.IsNullOrWhiteSpace(query))
                {
                    var match = SearchMatch.ExactOrOnlyOperator(vm.LockSuggestions, query);
                    if (match != null) vm.AddLocked(match.Name);
                }
                e.Handled = true;
                break;
            case Key.Escape:
                vm.LockSearchText = "";
                e.Handled = true;
                break;
        }
    }
}
