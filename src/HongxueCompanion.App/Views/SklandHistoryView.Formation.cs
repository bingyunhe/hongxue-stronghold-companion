using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using HongxueCompanion.App.Controls;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;
using HongxueCompanion.Core.Services.PassiveCapture;

namespace HongxueCompanion.App.Views;

public partial class SklandHistoryView
{
    internal GarrisonBoardData? Boards { get; set; }
    internal GarrisonRoundRouteStore? Routes { get; set; }

    private void AddFormation(StackPanel panel, RunTimeline run, RunRound round, SklandHistoryRecord record)
    {
        const int size = 36, ruler = 16;
        Equipment? Lookup(string name) => service!.FindEquipment(record, name);
        Brush ColorFor(string key) => (Brush)FindResource(key);
        var map = Boards?.Find(round.MapId);
        var match = map == null ? null : Routes?.Find(map.Id, run.Mode, round.Round,
            round.Enemies.Where(e => e.Kind != "悬赏").Select(e => e.Name).ToArray());
        var stage = match?.Grid;
        int columns = stage?[0].Length ?? 9, rows = stage?.Length ?? 4;
        int inset = stage == null ? ruler : 0;
        var origin = stage == null ? new BoardCell(1, 0) : DeployView.StageOrigin(run.Mode);
        var canvas = new Canvas { Width = inset + columns * size, Height = inset + rows * size, ClipToBounds = true };
        if (stage != null)
        {
            map = Routes!.BossMapFor(map!, run.Mode, round.Round);
            DeployView.DrawStageGrid(canvas, stage, ColorFor("SectionBackgroundBrush"), ColorFor("LineBrush"), 0, columns, size);
            foreach (var (cell, type) in map.AllCells())
            {
                if (type != BoardCellType.Defense && !GarrisonMap.CanDeploy(type, false)) continue;
                int col = cell.Col + origin.Col, row = cell.Row + origin.Row;
                Terrain(col, row, type);
                if (stage.Length == 6 || type == BoardCellType.Defense) Terrain(columns - 1 - col, row, type);
            }
        }
        else
        {
            for (int col = 0; col < columns; col++) Ruler((col + 2).ToString(), inset + col * size, 0, size, ruler);
            for (int row = 0; row < rows; row++)
            {
                Ruler(((char)('A' + row)).ToString(), 0, inset + row * size, ruler, size);
                for (int col = 0; col < columns; col++)
                    Terrain(col, row, map?.At(new(col - origin.Col, row)) ?? BoardCellType.Blocked);
            }
        }

        var gates = new HashSet<BoardCell>();
        bool hasCandidate = false;
        if (match?.Status is GarrisonRouteStatus.Confirmed or GarrisonRouteStatus.Candidates)
            foreach (var route in match.Routes) DrawRoute(route, false);
        if (map != null && Routes != null)
            foreach (var enemy in round.Enemies.Where(e => e.Kind == "悬赏"))
                foreach (var route in Routes.FindBountyPaths(map.Id, run.Mode, round.Round, enemy.Name, null))
                    DrawRoute(route, true);

        foreach (var unit in round.Units.Where(u => u.Row >= 0))
            Place(Tile(unit), inset + (unit.Col + origin.Col) * size + 1, inset + (unit.Row + origin.Row) * size + 1);
        panel.Children.Add(new Viewbox { Child = canvas, StretchDirection = StretchDirection.DownOnly });
        if (map == null) panel.Children.Add(Label("未记录地图，仅显示站位", "TextSecondaryBrush", 10));
        else if (hasCandidate)
            panel.Children.Add(Label("虚线为候选路线", "TextSecondaryBrush", 10));
        else if (match?.Status != GarrisonRouteStatus.Confirmed)
            panel.Children.Add(Label("本回合未匹配到出怪路线", "TextSecondaryBrush", 10));

        if (round.Units.Any(u => u.Row == -1))
        {
            panel.Children.Add(Label("整备席", "TextSecondaryBrush"));
            var bench = new UniformGrid { Columns = 10, Rows = 1 };
            for (int col = 0; col < 10; col++)
            {
                var tile = Tile(round.Units.FirstOrDefault(u => u.Row == -1 && u.Col == col));
                tile.Margin = new Thickness(1);
                bench.Children.Add(tile);
            }
            panel.Children.Add(new Viewbox { Child = bench, StretchDirection = StretchDirection.DownOnly });
        }
        else panel.Children.Add(Label("整备席空", "TextSecondaryBrush"));
        if (round.Stored is { Length: > 0 } stored)
        {
            var rack = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
            EquipmentVisual.FillRack(rack, stored, Lookup);
            panel.Children.Add(rack);
        }

        void Place(UIElement element, double x, double y)
        {
            Canvas.SetLeft(element, x);
            Canvas.SetTop(element, y);
            canvas.Children.Add(element);
        }

        void Ruler(string text, int x, int y, int width, int height)
        {
            var label = Label(text, "TextSecondaryBrush", 11);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.Margin = new Thickness(0);
            Place(new Border { Width = width, Height = height, Child = label }, x, y);
        }

        void Terrain(int col, int row, BoardCellType type)
        {
            var tile = DeployView.TerrainTile(this, type, size, stage != null);
            tile.Tag = type;
            Place(tile, inset + col * size + 1, inset + row * size + 1);
        }

        void DrawRoute(GarrisonRoundRoute route, bool bounty)
        {
            hasCandidate |= route.Candidate || bounty;
            var brush = ColorFor(route.Path.Flying || bounty ? "AccentBrush" : "DangerBrush");
            foreach (var segment in route.Path.Segments)
            {
                if (segment.Length == 0) continue;
                bool stationary = segment.All(c => c == segment[0]);
                IReadOnlyList<BoardCell> path = segment;
                if (stage != null && segment[0].Col == columns / 2 && gates.Add(segment[0]))
                    Terrain(segment[0].Col, segment[0].Row, BoardCellType.Spawn);
                if (stage is { Length: 6 } && !stationary && ReferenceEquals(segment, route.Path.Segments[^1]))
                    path = DeployView.ConnectStageExit(segment, map!, origin, columns);
                var points = new PointCollection(path.Select(c => new Point(
                    inset + (c.Col + (stage == null ? origin.Col : 0) + .5) * size, inset + (c.Row + .5) * size)));
                if (stationary)
                {
                    Place(new Ellipse { Width = 9, Height = 9, Stroke = brush, StrokeThickness = 2 }, points[0].X - 4.5, points[0].Y - 4.5);
                    continue;
                }
                canvas.Children.Add(new Polyline { Points = points, Stroke = brush, StrokeThickness = 2.8,
                    StrokeDashArray = route.Candidate || bounty ? [3, 2] : null, IsHitTestVisible = false });
                var end = points[^1];
                var direction = end - points.Last(p => p != end);
                direction.Normalize();
                var normal = new Vector(-direction.Y, direction.X);
                canvas.Children.Add(new Polygon { Fill = brush, IsHitTestVisible = false,
                    Points = [end, end - direction * 12 + normal * 6, end - direction * 12 - normal * 6] });
            }
        }

        Border Tile(RunUnit? unit)
        {
            var tile = new Border { Width = size - 2, Height = size - 2, Background = ColorFor("SectionBackgroundBrush"),
                BorderBrush = ColorFor(unit?.Elite == true ? "EliteBrush" : "LineBrush"),
                BorderThickness = new Thickness(unit?.Elite == true ? 2 : 1) };
            if (unit == null) return tile;
            var op = service!.FindOperator(record, unit.Name);
            var portrait = new Avatar { Source = op?.IconPath, Text = unit.Name };
            var facing = unit.Row >= 0 ? unit.Facing : null;
            if (unit.Elite)
                portrait.Badge = new TextBlock { Text = "★", FontSize = facing.HasValue ? 9 : 11,
                    LineHeight = facing.HasValue ? 9 : double.NaN, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                    Foreground = ColorFor("EliteTextBrush"),
                    Background = ColorFor("CardBackgroundBrush"), HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top };
            var layers = new Grid { Children = { portrait } };
            if (unit.Equipment.Length > 0)
            {
                // Keep the entire edge midpoint free even when multiple items are worn.
                var badges = EquipmentVisual.BadgeStrip(unit.Equipment, Lookup,
                    facing is Facing.Right or Facing.Down or Facing.Left ? 9 : 13,
                    facing == Facing.Down ? Orientation.Vertical : Orientation.Horizontal);
                if (facing.HasValue && !unit.Elite) badges.Margin = new Thickness(1);
                layers.Children.Add(badges);
            }
            string tip = unit.Name + (unit.Elite ? " · 精锐" : "");
            if (facing is { } direction)
            {
                var (x, y) = PlacementCells.Vector(direction);
                // Use the full cell so WPF doesn't clip the right and bottom strokes at the inset frame.
                var center = new Point(size / 2, size / 2);
                var axis = new Vector(x, y);
                var side = new Vector(-y, x);
                var edge = center + axis * 16.5;
                var start = edge - side * 8;
                var end = edge + side * 8;
                var stripe = new Line
                {
                    X1 = start.X, Y1 = start.Y, X2 = end.X, Y2 = end.Y,
                    StrokeThickness = 2.5, IsHitTestVisible = false,
                    Margin = new Thickness(-tile.BorderThickness.Left - 1)
                };
                stripe.SetResourceReference(Shape.StrokeProperty, "SuccessBrush");
                layers.Children.Add(stripe);
                var arrow = new Polygon
                {
                    Points = [center + axis * 16, center + axis * 4.5 + side * 5.25, center + axis * 4.5 - side * 5.25],
                    StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false,
                    Margin = stripe.Margin
                };
                arrow.SetResourceReference(Shape.FillProperty, "SuccessBrush");
                arrow.SetResourceReference(Shape.StrokeProperty, "CardBackgroundBrush");
                layers.Children.Add(arrow);
                tip += " · " + PlacementCells.FacingText(direction);
            }
            tile.Child = layers;
            tile.ToolTip = tip;
            return tile;
        }
    }
}
