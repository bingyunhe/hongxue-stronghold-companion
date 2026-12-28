using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.App.Views;

internal sealed record BoardRoute(GarrisonRoundPath Path, bool Candidate, bool Bounty);
internal sealed record BoardRoutes(string MapId, IReadOnlyList<BoardRoute> Routes, RouteClock Clock);

// Both surfaces follow the same phase even when one of them is temporarily hidden.
internal sealed class RouteClock
{
    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(2);
    private readonly DispatcherTimer _timer = new() { Interval = Duration };
    private readonly Stopwatch _phase = new();
    private event Action? Changed;
    internal int Step { get; private set; }
    internal bool Running => _timer.IsEnabled;

    internal RouteClock()
    {
        _timer.Tick += (_, _) => Select(Step + 1);
    }

    internal void Select(int step)
    {
        Step = step;
        _timer.Stop();
        _phase.Restart();
        _timer.Start();
        Changed?.Invoke();
    }

    internal void Listen(Action draw)
    {
        Changed -= draw;
        Changed += draw;
        if (!Running)
        {
            _phase.Restart();
            _timer.Start();
        }
        draw();
    }

    internal void Stop(Action draw)
    {
        Changed -= draw;
        if (Changed != null) return;
        _timer.Stop();
        _phase.Reset();
        Step = 0;
    }

    internal void Animate(MatrixTransform transform, PathGeometry geometry)
    {
        var animation = new MatrixAnimationUsingPath
        {
            PathGeometry = geometry, Duration = Duration, DoesRotateWithTangent = true,
            BeginTime = -_phase.Elapsed
        };
        Timeline.SetDesiredFrameRate(animation, 24);
        transform.BeginAnimation(MatrixTransform.MatrixProperty, animation);
    }
}

public partial class DeployView
{
    private RouteClock _routeClock = new();
    private readonly RouteClock _previewClock = new();
    private RouteClock PlaybackClock => _previewRound.HasValue ? _previewClock : _routeClock;
    private readonly HashSet<string> _expandedGates = [];
    private Dictionary<string, GarrisonRoundRoute[]> _bountyRoutes = [];
    internal BoardRoutes? CurrentBoardRoutes { get; private set; }
    internal event Action? BoardRoutesChanged;
    private readonly MatrixTransform _routeArrowTransform = new();
    private readonly List<(List<Border> Rows, List<Polyline> Lines, PathGeometry Geometry)> _routeRows = [];
    private readonly Polygon _routeArrow = new()
    {
        Points = [new(-4, -3.5), new(4, 0), new(-4, 3.5), new(-2, 0)],
        IsHitTestVisible = false, Visibility = Visibility.Hidden
    };
    private readonly Rectangle _routeGate = new() { Width = S - 2, Height = S - 2, RadiusX = 2, RadiusY = 2,
        StrokeThickness = 2.4, IsHitTestVisible = false, Visibility = Visibility.Hidden };
    private enum BossView { Left, Right, Full }
    private BossView? _bossViewOverride;
    private BoardSide? _recognizedBossSide;
    private string? _recognizedBossMap;
    private BoardSide _drawnBossSide;
    private int _bossColumns, _bossColOffset, _bossColEnd;
    private BoardCell _bossPlanOrigin;

    private bool SoloBoss => _routeMode is "入门协议" or "极速模拟" ||
        _routeMode?.StartsWith("规程等级", StringComparison.Ordinal) == true;

    private bool IsBossRound(string? mode, int? round) =>
        round is int value && _roundRouteStore?.PlacementWaveRound(mode, value) >= 14;

    private BoardSide RecognizedBossSideFor(GarrisonMap? map) =>
        _recognizedBossMap == map?.Id ? _recognizedBossSide ?? BoardSide.Left : BoardSide.Left;

    private BossView BossViewFor(GarrisonMap map) => SoloBoss ? BossView.Left :
        (_previewRound.HasValue ? _previewBossView : _bossViewOverride) ?? (RecognizedBossSideFor(map) == BoardSide.Right ? BossView.Right : BossView.Left);

    private BoardSide BossSideFor(GarrisonMap map, BossView view) => view switch
    {
        BossView.Left => BoardSide.Left,
        BossView.Right => BoardSide.Right,
        _ => RecognizedBossSideFor(map)
    };

    private void OnToggleBossSide(object sender, RoutedEventArgs e)
    {
        if (SoloBoss || DisplayMap is not { } map) return;
        var view = BossViewFor(map) switch
        {
            BossView.Left => BossView.Right,
            BossView.Right => BossView.Full,
            _ => BossView.Left
        };
        if (_previewRound.HasValue)
        {
            _previewBossView = view;
            DrawBoard();
            return;
        }
        _bossViewOverride = view;
        _routeMap = null;
        _lastPos.Clear();
        DrawBoard();
    }

    internal static BoardCell StageOrigin(string? mode) => mode == "入门协议" ? new(3, 13) : new(1, 1);

    // Only the final moving segment on six-row stages enters a defense gate.
    internal static IReadOnlyList<BoardCell> ConnectStageExit(IReadOnlyList<BoardCell> route, GarrisonMap map, BoardCell origin, int columns)
    {
        if (route[^1] is not { Row: 5 } exit || exit.Col != 1 && exit.Col != columns - 2) return route;
        var gate = map.AllCells().Single(tile => tile.Type == BoardCellType.Defense).Cell;
        int col = origin.Col + gate.Col;
        if (exit.Col != 1) col = columns - 1 - col;
        return [.. route.Take(route.Count - 1), new BoardCell(col, origin.Row + gate.Row)];
    }

    internal static Rectangle TerrainTile(FrameworkElement view, BoardCellType type, double size, bool stage)
    {
        var rect = new Rectangle { Width = size - 2, Height = size - 2, RadiusX = 3, RadiusY = 3 };
        Brush BrushFor(string key) => (Brush)view.FindResource(key);
        switch (type)
        {
            case BoardCellType.Ground: rect.Fill = BrushFor("SectionBackgroundBrush"); break;
            case BoardCellType.Special: rect.Fill = BrushFor("AccentSoftBrush"); rect.Stroke = BrushFor("AccentBorderBrush"); rect.StrokeDashArray = [2, 2]; break;
            case BoardCellType.High: rect.Fill = HighBrush; break;
            case BoardCellType.Defense: rect.Stroke = stage ? BossDefenseBrush : DefenseBrush; rect.StrokeThickness = 2; break;
            case BoardCellType.Spawn: rect.Stroke = BrushFor("DangerBrush"); rect.StrokeThickness = 2; break;
            default: rect.Fill = BrushFor("LineBrush"); rect.Opacity = 0.25; break;
        }
        return rect;
    }

    internal static void DrawStageGrid(Canvas canvas, string[] grid, Brush raised, Brush line, int firstCol, int endCol, double size)
    {
        for (int row = 0; row < grid.Length; row++)
        for (int col = firstCol; col < endCol; col++)
        {
            var tile = new Rectangle { Width = size - 2, Height = size - 2, RadiusX = 2, RadiusY = 2,
                Fill = grid[row][col] == '.' ? raised : line, IsHitTestVisible = false };
            Canvas.SetLeft(tile, (col - firstCol) * size + 1);
            Canvas.SetTop(tile, row * size + 1);
            canvas.Children.Add(tile);
        }
    }

    private double StageX(int col) => (col - _bossColOffset) * S;

    internal static (int First, int End) StageColumns(int columns, BoardSide? side) =>
        (side == BoardSide.Right ? columns / 2 : 0, side == BoardSide.Left ? columns / 2 + 1 : columns);

    internal static int StageColumn(int col, int columns, BoardSide side) =>
        side == BoardSide.Left ? col : columns - 1 - col;

    internal static Facing StageFacing(Facing facing, BoardSide side) => side == BoardSide.Right
        ? facing switch { Facing.Left => Facing.Right, Facing.Right => Facing.Left, _ => facing } : facing;

    internal static IEnumerable<Point[]> BossRouteSegments(IReadOnlyList<BoardCell> route, int first, int endCol, double size)
    {
        bool VisibleBossColumn(int col) => col >= first && col < endCol;
        Point Project(BoardCell cell) => new((cell.Col - first + .5) * size, (cell.Row + .5) * size);
        if (route.All(cell => VisibleBossColumn(cell.Col)))
        {
            yield return route.Select(Project).ToArray();
            yield break;
        }

        // Keep only continuous pieces inside the visible cells, including the shared
        // central column. Route playback follows the same points as the drawn lines.
        var points = new List<Point>();
        double left = size / 2, right = (endCol - first - .5) * size;
        for (int i = 1; i < route.Count; i++)
        {
            var a = Project(route[i - 1]);
            var b = Project(route[i]);
            if (Math.Max(a.X, b.X) < left || Math.Min(a.X, b.X) > right) continue;
            var start = Intersect(a, b);
            var end = Intersect(b, a);
            if (start == end) continue;
            if (points.Count > 0 && (points[^1] != start || !VisibleBossColumn(route[i - 1].Col)))
            {
                yield return points.ToArray();
                points.Clear();
            }
            if (points.Count == 0) points.Add(start);
            points.Add(end);
        }
        if (points.Count > 0) yield return points.ToArray();

        Point Intersect(Point point, Point other)
        {
            double x = Math.Clamp(point.X, left, right);
            return x == point.X ? point : new(x, point.Y + (other.Y - point.Y) * (x - point.X) / (other.X - point.X));
        }
    }

    private void BuildRouteDetails(GarrisonRoundRouteMatch match, Dictionary<string, GarrisonRoundRoute[]> bountyRoutes,
        IReadOnlyDictionary<string, int>? counts)
    {
        var details = RoundEnemyPanel.RouteDetails;
        var canvas = match.Grid is null || _bossColumns > 0 ? BoardCanvas : StageRoutesCanvas;
        var lines = canvas.Children.OfType<Polyline>().ToLookup(p => p.Tag, ReferenceEqualityComparer.Instance);
        var phases = new Dictionary<GarrisonRoundPath, int>();
        foreach (var gate in match.Routes.Where(r => r.Enemies.Count > 0).GroupBy(r => r.Path.Lane))
        {
            var label = gate.Key switch { "upper" => "上口", "lower" => "下口", _ => "战区" };
            var total = match.GateTotals[gate.Key];
            int kinds = gate.SelectMany(r => r.Enemies.Keys).Distinct().Count();
            bool foldable = kinds > 4 && match.Status == GarrisonRouteStatus.Candidates;
            var heading = new TextBlock { Text = $"{label} · {total} 只", VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 2, 0, 2) };
            var rows = new List<Border>();
            var header = new DockPanel { Tag = gate.Key, Margin = new Thickness(2, 3, 0, 3), MinHeight = 20 };
            var dot = new Ellipse { Width = 7, Height = 7, Margin = new Thickness(0, 0, 4, 0) };
            dot.SetResourceReference(Shape.FillProperty, gate.Key == "lower" ? "SuccessTextBrush" : "AccentSolidBrush");
            header.Children.Add(dot);
            if (foldable)
            {
                heading.Text += $"（{kinds} 种候选）";
                var toggle = new Button { Style = (Style)FindResource("SmallActionButton"), Height = 22,
                    Padding = new Thickness(6, 0, 6, 0), Content = _expandedGates.Contains(gate.Key) ? "收起 ▴" : "展开 ▾" };
                DockPanel.SetDock(toggle, Dock.Right);
                header.Children.Add(toggle);
                toggle.Click += (_, _) =>
                {
                    bool expand = _expandedGates.Add(gate.Key);
                    if (!expand) _expandedGates.Remove(gate.Key);
                    toggle.Content = expand ? "收起 ▴" : "展开 ▾";
                    foreach (var row in rows) row.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
                };
            }
            else if (match.RosterMismatch || total.Min != total.Max) heading.Text += "（候选）";
            header.SetResourceReference(TextElement.ForegroundProperty, "TextPrimaryBrush");
            header.Children.Add(new Viewbox { Child = heading, StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Left });
            details.Children.Add(header);
            int number = 0;
            foreach (var route in gate)
            {
                number++;
                var items = new WrapPanel();
                if (gate.Count() > 1 || route.Path.Flying)
                {
                    var caption = new TextBlock { Text = (route.Path.Flying ? "航线 " : "路线 ") + number,
                        FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 3) };
                    caption.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                    items.Children.Add(caption);
                }
                foreach (var (name, count) in route.Enemies)
                    items.Children.Add(RouteEnemyChip(name, count));
                var row = new Border { Child = items, CornerRadius = new CornerRadius(6), Padding = new Thickness(3, 3, 0, 0),
                    Margin = new Thickness(0, 0, 0, 2), Tag = route };
                if (foldable && !_expandedGates.Contains(gate.Key)) row.Visibility = Visibility.Collapsed;
                rows.Add(row);
                details.Children.Add(row);
                AddPlayback(row, route);
            }
        }
        foreach (var (name, paths) in bountyRoutes)
        {
            var heading = new WrapPanel { Margin = new Thickness(2, 4, 0, 0) };
            var label = new TextBlock { Text = "悬赏", FontSize = 12, FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 6, 4), VerticalAlignment = VerticalAlignment.Center };
            label.SetResourceReference(TextBlock.ForegroundProperty, "WarningTextBrush");
            heading.Children.Add(label);
            var count = counts?.GetValueOrDefault(name) ?? 0;
            heading.Children.Add(RouteEnemyChip(name, count > 0 ? new SpawnCount(count, count) : null, bounty: true));
            details.Children.Add(heading);
            if (paths.Length == 0)
            {
                var note = new TextBlock { Text = "额外敌人，关卡数据未标明出怪口", TextWrapping = TextWrapping.Wrap, FontSize = 11 };
                note.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                details.Children.Add(note);
            }
            for (int i = 0; i < paths.Length; i++)
            {
                var route = paths[i];
                var pathLabel = new TextBlock { Text = $"{(route.Path.Lane == "upper" ? "上口" : "下口")} · 候选{(route.Path.Flying ? "航线" : "路线")} {i + 1}", FontSize = 11.5 };
                pathLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
                var row = new Border { Child = pathLabel, Padding = new Thickness(4, 2, 2, 2), Tag = route };
                details.Children.Add(row);
                AddPlayback(row, route);
            }
        }

        void AddPlayback(Border row, GarrisonRoundRoute route)
        {
            var strokes = lines[route].Where(s => s.Points.Count > 1).ToArray();
            if (strokes.Length == 0) return;
            row.Cursor = Cursors.Hand;
            row.ToolTip = "点击查看对应路线";
            row.MouseLeftButtonUp += (_, e) =>
            {
                PlaybackClock.Select(phases[route.Path]);
                e.Handled = true;
            };
            if (phases.TryGetValue(route.Path, out int phase))
            {
                _routeRows[phase].Rows.Add(row);
                _routeRows[phase].Lines.AddRange(strokes);
                return;
            }
            phases.Add(route.Path, _routeRows.Count);
            var geometry = new PathGeometry();
            foreach (var stroke in strokes)
                geometry.Figures.Add(new PathFigure(stroke.Points[0],
                    [new PolyLineSegment(stroke.Points.Skip(1), true)], false));
            geometry.Freeze();
            _routeRows.Add(([row], [..strokes], geometry));
        }
        if (_routeRows.Count == 0) return;
        _routeArrow.RenderTransform = _routeArrowTransform;
        _routeArrow.SetResourceReference(Shape.StrokeProperty, "CardBackgroundBrush");
        _routeArrow.StrokeThickness = 0.8;
        canvas.Children.Add(_routeGate);
        canvas.Children.Add(_routeArrow);
    }

    private void UpdateRoutePlayback()
    {
        // A preview must not seek the real round's in-game overlay.
        (_previewRound.HasValue ? _routeClock : _previewClock).Stop(ShowRoutePhase);
        if (!BoardCard.IsVisible || _routeRows.Count == 0)
        {
            PlaybackClock.Stop(ShowRoutePhase);
            _routeArrowTransform.BeginAnimation(MatrixTransform.MatrixProperty, null);
            _routeArrow.Visibility = _routeGate.Visibility = Visibility.Hidden;
            RoutePhaseNumber.Visibility = Visibility.Collapsed;
            return;
        }
        PlaybackClock.Listen(ShowRoutePhase);
    }

    private void ShowRoutePhase()
    {
        int index = PlaybackClock.Step % _routeRows.Count;
        var phase = $"{index + 1} / {_routeRows.Count}";
        RoutePhaseNumber.Text = _previewRound.HasValue ? $"路线 {phase}" : phase;
        RoutePhaseNumber.Visibility = Visibility.Visible;
        var activeRoute = (GarrisonRoundRoute)_routeRows[index].Rows[0].Tag;
        foreach (var header in RoundEnemyPanel.RouteDetails.Children.OfType<DockPanel>())
            header.SetResourceReference(TextElement.ForegroundProperty,
                activeRoute.Enemies.Count > 0 && Equals(header.Tag, activeRoute.Path.Lane) ? "AccentBrush" : "TextPrimaryBrush");
        for (int i = 0; i < _routeRows.Count; i++)
        {
            var (rows, lines, geometry) = _routeRows[i];
            bool active = i == index;
            foreach (var row in rows)
            {
                if (active) row.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
                else row.ClearValue(Border.BackgroundProperty);
            }
            foreach (var line in lines) line.Opacity = active ? 1 : .22;
            if (!active) continue;
            var brush = lines[0].Stroke;
            _routeGate.Stroke = _routeArrow.Fill = brush;
            var start = geometry.Figures[0].StartPoint;
            Canvas.SetLeft(_routeGate, start.X - _routeGate.Width / 2);
            Canvas.SetTop(_routeGate, start.Y - _routeGate.Height / 2);
            _routeArrow.Visibility = _routeGate.Visibility = Visibility.Visible;
            PlaybackClock.Animate(_routeArrowTransform, geometry);
        }
    }
}
