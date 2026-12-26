// Modified for ASP Assistant Regulation on 2026-11-09; see NOTICE.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.ViewModels;

namespace HongxueCompanion.App.Views;

public partial class EnemyView : UserControl
{
    private readonly HashSet<string> _collapsedTypes = [];

    private readonly HashSet<int> _expandedRounds = [];
    private int _forecastRevision;
    private int? _collapsedCurrentRound;
    private ForecastRow? _pressedRow;

    private void OnForecastRowLoaded(object sender, RoutedEventArgs e) => RenderForecast((Grid)sender);

    private void OnForecastRowChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        var panel = (Grid)sender;
        panel.Children.Clear();
        panel.ColumnDefinitions.Clear();
        if (panel.IsLoaded) RenderForecast(panel);
    }

    private static ForecastRow? ClickableRow(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border { DataContext: ForecastRow { Enemies.Count: > 0 } row, Child: Grid body }) return null;
        var button = body.Children.OfType<Button>().Single();
        return e.OriginalSource is Visual source && (source == button || button.IsAncestorOf(source)) ? null : row;
    }

    private void OnForecastRowDown(object sender, MouseButtonEventArgs e) => _pressedRow = ClickableRow(sender, e);

    private void OnForecastRowLeave(object sender, MouseEventArgs e) => _pressedRow = null;

    private void OnForecastRowClick(object sender, MouseButtonEventArgs e)
    {
        var row = _pressedRow;
        _pressedRow = null;
        if (row == null || !ReferenceEquals(row, ClickableRow(sender, e))) return;
        var body = (Grid)((Border)sender).Child;
        if (row.Current) _collapsedCurrentRound = _collapsedCurrentRound == row.Round ? null : row.Round;
        else if (!_expandedRounds.Remove(row.Round)) _expandedRounds.Add(row.Round);
        RenderForecast(body.Children.OfType<Grid>().Single());
        e.Handled = true;
    }

    private void RenderForecast(Grid panel)
    {
        if (panel.DataContext is not ForecastRow row || DataContext is not EnemyViewModel model) return;
        if (_forecastRevision != model.ForecastRevision)
        {
            _forecastRevision = model.ForecastRevision;
            _expandedRounds.Clear();
            _collapsedCurrentRound = null;
        }
        if (row.Current)
        {
            if (_collapsedCurrentRound != row.Round) _collapsedCurrentRound = null;
            _expandedRounds.Remove(row.Round);
        }
        bool expanded = row.Enemies.Count > 0 && (row.Current
            ? _collapsedCurrentRound != row.Round : _expandedRounds.Contains(row.Round));
        if (panel.Children.Count > 0 && (Grid.GetRow(panel) == 1) == expanded) return;
        panel.Children.Clear();
        panel.ColumnDefinitions.Clear();
        Grid.SetRow(panel, expanded ? 1 : 0);
        Grid.SetColumn(panel, expanded ? 0 : 2);
        Grid.SetColumnSpan(panel, expanded ? 5 : 1);
        if (row.Enemies.Count == 0) return;
        var cards = expanded ? new WrapPanel() : null;
        if (cards != null) panel.Children.Add(cards);
        foreach (var enemy in row.Enemies)
        {
            var chip = EnemyDetails.RouteEnemyChip(this, enemy.Name,
                enemy.Count is int n ? new SpawnCount(n, n) : null, enemy.Bounty, enemy.Leader,
                compact: !expanded, currentMode: model.CurrentMode);
            if (cards != null)
            {
                cards.Children.Add(chip);
                continue;
            }
            // Short labels keep their natural width. Longer names share the remaining space.
            Grid.SetColumn(chip, panel.Children.Count);
            panel.Children.Add(chip);
            chip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            panel.ColumnDefinitions.Add(new ColumnDefinition { MaxWidth = Math.Ceiling(chip.DesiredSize.Width) });
        }
    }

    private void OnVariantOpening(object sender, ToolTipEventArgs e)
    {
        if (sender is not Border { DataContext: EnemyVariant variant } chip ||
            EnemyCatalog.Default.Find(variant.SpecialEnemyId) is not { } profile) return;
        e.Handled = true;
        EnemyDetails.Open(chip, profile);
    }

    private void OnHiddenBossChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        ((Expander)sender).IsExpanded = false;

    private void OnTypeLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Expander { DataContext: EnemyTypeEntry type } section)
            section.IsExpanded = !_collapsedTypes.Contains(type.TypeName);
    }

    private void OnTypeExpansionChanged(object sender, RoutedEventArgs e)
    {
        if (sender != e.OriginalSource || sender is not Expander { IsLoaded: true, DataContext: EnemyTypeEntry type } section) return;
        if (section.IsExpanded) _collapsedTypes.Remove(type.TypeName);
        else _collapsedTypes.Add(type.TypeName);
    }

    public EnemyView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => _forecastRevision = -1;
    }
}
