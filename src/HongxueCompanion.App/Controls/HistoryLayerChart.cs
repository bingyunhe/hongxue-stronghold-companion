using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.App.Controls;

public sealed class HistoryLayerChart : Canvas
{
    private HistoryLayerPoint[] points = [];
    private Func<HistoryLayerPoint, string> name = null!;
    internal event Action<Button, SklandHistoryRecord>? MatchSelected;

    public HistoryLayerChart() => SizeChanged += (_, _) => Draw();

    internal void SetPoints(HistoryLayerPoint[] values, Func<HistoryLayerPoint, string> covenantName)
    {
        points = values;
        name = covenantName;
        Draw();
    }

    private void Draw()
    {
        Children.Clear();
        if (points.Length == 0 || ActualWidth < 32 || ActualHeight < 65) return;
        var spacing = ActualWidth / points.Length;
        var baseline = ActualHeight - 17;
        var range = Math.Max(1, points.Max(p => p.Covenant.Layer));
        double Y(double value) => baseline - 4 - (baseline - 60) * value / range;
        var nodes = points.Select((p, i) => new Point(spacing * (i + 0.5), Y(p.Covenant.Layer))).ToArray();
        var line = new PathFigure { StartPoint = nodes[0], IsFilled = false };
        for (int i = 1; i < nodes.Length; i++)
        {
            var middle = (nodes[i - 1].X + nodes[i].X) / 2;
            line.Segments.Add(new BezierSegment(new(middle, nodes[i - 1].Y), new(middle, nodes[i].Y), nodes[i], true));
        }
        var area = line.Clone();
        area.IsFilled = area.IsClosed = true;
        area.Segments.Add(new LineSegment(new(nodes[^1].X, baseline), false));
        area.Segments.Add(new LineSegment(new(nodes[0].X, baseline), false));
        var fill = new Path { Data = new PathGeometry([area]), IsHitTestVisible = false };
        fill.SetResourceReference(Shape.FillProperty, "AccentTintBrush");
        Children.Add(fill);
        var curve = new Path { Data = new PathGeometry([line]), StrokeThickness = 2, IsHitTestVisible = false };
        curve.SetResourceReference(Shape.StrokeProperty, "AccentBrush");
        Children.Add(curve);

        var mean = points.Average(p => p.Covenant.Layer);
        var guide = new Line { X1 = 0, X2 = ActualWidth, Y1 = Y(mean), Y2 = Y(mean), StrokeDashArray = [3, 3], IsHitTestVisible = false };
        guide.SetResourceReference(Shape.StrokeProperty, "TextSecondaryBrush");
        Children.Add(guide);
        var label = new TextBlock { Text = $"均 {mean:0.#}", FontSize = 10 };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        Children.Add(label);
        for (int i = 0; i < nodes.Length; i++)
        {
            var point = points[i];
            var node = nodes[i];
            var glyph = new CovenantIcon { Covenant = name(point), Width = 14, Height = 14 };
            var number = new TextBlock { Text = point.Covenant.Layer.ToString(), FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center };
            var dot = new Ellipse { Width = 6, Height = 6, HorizontalAlignment = HorizontalAlignment.Center };
            dot.SetResourceReference(Shape.FillProperty, "AccentBrush");
            var stack = new StackPanel();
            stack.Children.Add(glyph);
            stack.Children.Add(number);
            stack.Children.Add(dot);
            var summary = $"{point.Record.PlayedAt?.LocalDateTime:MM-dd HH:mm} · {SklandSeasonStatistics.Difficulty(point.Record)} · {name(point)} {point.Covenant.Layer} 层 · {(point.Record.Success ? "模拟完成" : "模拟中断")}";
            var button = new Button { Content = stack, Width = spacing, Padding = new Thickness(0), BorderThickness = new Thickness(0),
                Background = Brushes.Transparent, ToolTip = summary, Cursor = System.Windows.Input.Cursors.Hand };
            button.SetResourceReference(StyleProperty, "ClickableButtonBase");
            button.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
            AutomationProperties.SetName(button, summary);
            button.Click += (_, _) => MatchSelected?.Invoke(button, point.Record);
            Children.Add(button);
            button.Measure(new Size(spacing, double.PositiveInfinity));
            SetLeft(button, node.X - spacing / 2);
            SetTop(button, node.Y - button.DesiredSize.Height + 3);
            var bar = new Border { Width = Math.Max(2, spacing - 5), Height = 4, CornerRadius = new CornerRadius(2) };
            bar.SetResourceReference(Border.BackgroundProperty, point.Record.Success ? "SuccessBrush" : "DangerBrush");
            Children.Add(bar);
            SetLeft(bar, i * spacing + 2);
            SetTop(bar, baseline + 6);
        }
    }
}
