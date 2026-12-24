using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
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
        _timer.Tick += (_, _) =>
        {
            Step++;
            _phase.Restart();
            Changed?.Invoke();
        };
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
        _bossViewOverride ?? (RecognizedBossSideFor(map) == BoardSide.Right ? BossView.Right : BossView.Left);

    private BoardSide BossSideFor(GarrisonMap map, BossView view) => view switch
    {
        BossView.Left => BoardSide.Left,
        BossView.Right => BoardSide.Right,
        _ => RecognizedBossSideFor(map)
    };

    private void OnToggleBossSide(object sender, RoutedEventArgs e)
    {
        if (SoloBoss || DisplayMap is not { } map) return;
        _bossViewOverride = BossViewFor(map) switch
        {
            BossView.Left => BossView.Right,
            BossView.Right => BossView.Full,
            _ => BossView.Left
        };
        _routeMap = null;
        _lastPos.Clear();
        DrawBoard();
    }

    private void DrawStageGrid(Canvas canvas, string[] grid, Brush raised, Brush line, int firstCol, int endCol)
    {
        for (int row = 0; row < grid.Length; row++)
        for (int col = firstCol; col < endCol; col++)
        {
            var tile = new Rectangle { Width = S - 2, Height = S - 2, RadiusX = 2, RadiusY = 2,
                Fill = grid[row][col] == '.' ? raised : line, IsHitTestVisible = false };
            Canvas.SetLeft(tile, StageX(col) + 1);
            Canvas.SetTop(tile, row * S + 1);
            canvas.Children.Add(tile);
        }
    }

    private double StageX(int col) => (col - _bossColOffset) * S;

    private bool VisibleBossColumn(int col) => col >= _bossColOffset && col < _bossColEnd;

    private IEnumerable<Point[]> BossRouteSegments(IReadOnlyList<BoardCell> route)
    {
        Point Project(BoardCell cell) => new(StageX(cell.Col) + S / 2, (cell.Row + .5) * S);
        if (route.All(cell => VisibleBossColumn(cell.Col)))
        {
            yield return route.Select(Project).ToArray();
            yield break;
        }

        // Keep only continuous pieces inside the visible cells, including the shared
        // central column. Route playback follows the same points as the drawn lines.
        var points = new List<Point>();
        double left = S / 2, right = BoardCanvas.Width - S / 2;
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

    private void BuildRouteDetails(GarrisonRoundRouteMatch match, Dictionary<string, GarrisonRoundRoute[]> bountyRoutes)
    {
        var canvas = match.Grid is null || _bossColumns > 0 ? BoardCanvas : StageRoutesCanvas;
        var lines = canvas.Children.OfType<Polyline>().ToLookup(p => p.Tag, ReferenceEqualityComparer.Instance);
        var phases = new Dictionary<GarrisonRoundPath, int>();
        foreach (var gate in match.Routes.Where(r => r.Enemies.Count > 0).GroupBy(r => r.Path.Lane))
        {
            var label = gate.Key switch { "upper" => "上口", "lower" => "下口", _ => "战区" };
            var total = match.GateTotals[gate.Key];
            var heading = new TextBlock { Text = $"{label} · {total} 只" + (match.RosterMismatch || total.Min != total.Max ? "（候选）" : ""),
                FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 0, 2) };
            heading.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            RouteDetails.Children.Add(heading);
            int number = 0;
            foreach (var route in gate)
            {
                number++;
                var items = new WrapPanel();
                if (gate.Count() > 1 || route.Path.Flying)
                    AddItem((route.Path.Flying ? "航线 " : "路线 ") + number, "TextSecondaryBrush");
                foreach (var (name, count) in route.Enemies)
                    AddItem($"{name} ×{count}", "TextPrimaryBrush");
                var row = new Border { Child = items, CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 2, 2, 2),
                    Margin = new Thickness(0, 0, 0, 2), Tag = route };
                RouteDetails.Children.Add(row);
                AddPlayback(row, route);

                void AddItem(string value, string color)
                {
                    var text = new TextBlock { Text = value, FontSize = 11.5, TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 0, 7, 0) };
                    text.SetResourceReference(TextBlock.ForegroundProperty, color);
                    items.Children.Add(text);
                }
            }
        }
        foreach (var (name, paths) in bountyRoutes)
        {
            var heading = new TextBlock { Text = paths.Length == 0 ? $"悬赏 {name}（额外敌人，关卡数据未标明出怪口）" : $"悬赏 {name}",
                TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 2, 0, 4) };
            heading.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            RouteDetails.Children.Add(heading);
            for (int i = 0; i < paths.Length; i++)
            {
                var route = paths[i];
                var label = new TextBlock { Text = $"{(route.Path.Lane == "upper" ? "上口" : "下口")} · 候选{(route.Path.Flying ? "航线" : "路线")} {i + 1}", FontSize = 11.5 };
                label.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
                var row = new Border { Child = label, Padding = new Thickness(4, 2, 2, 2), Tag = route };
                RouteDetails.Children.Add(row);
                AddPlayback(row, route);
            }
        }

        void AddPlayback(Border row, GarrisonRoundRoute route)
        {
            var strokes = lines[route].Where(s => s.Points.Count > 1).ToArray();
            if (strokes.Length == 0) return;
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
        if (!BoardCard.IsVisible || _routeRows.Count == 0)
        {
            _routeClock.Stop(ShowRoutePhase);
            _routeArrowTransform.BeginAnimation(MatrixTransform.MatrixProperty, null);
            _routeArrow.Visibility = _routeGate.Visibility = Visibility.Hidden;
            RoutePhaseNumber.Visibility = Visibility.Collapsed;
            return;
        }
        _routeClock.Listen(ShowRoutePhase);
    }

    private void ShowRoutePhase()
    {
        int index = _routeClock.Step % _routeRows.Count;
        RoutePhaseNumber.Text = $"{index + 1} / {_routeRows.Count}";
        RoutePhaseNumber.Visibility = Visibility.Visible;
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
            _routeClock.Animate(_routeArrowTransform, geometry);
        }
    }
}
