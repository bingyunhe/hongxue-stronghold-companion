using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.App.Controls;

public sealed class SklandTitleRadar : Canvas
{
    public SklandTitleRadar()
    {
        Width = 300;
        Height = 262;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
    }

    public void SetCounts(Dictionary<string, int>? counts)
    {
        Children.Clear();
        var axes = SklandCareerSummary.Dimensions;
        var values = axes.Select(axis => counts?.GetValueOrDefault(axis.Key) ?? 0).ToArray();
        var max = Math.Max(1, values.Max());
        Point Vertex(int index, double radius)
        {
            double angle = index * Math.PI / 3;
            return new(Width / 2 + radius * Math.Sin(angle), Height / 2 - radius * Math.Cos(angle));
        }
        for (int ring = 3; ring > 0; ring--)
        {
            var hexagon = new Polygon { Points = new(Enumerable.Range(0, 6).Select(i => Vertex(i, 68d * ring / 3))) };
            hexagon.SetResourceReference(Shape.StrokeProperty, "BorderBrush");
            if (ring == 3) hexagon.SetResourceReference(Shape.FillProperty, "SectionBackgroundBrush");
            else hexagon.StrokeDashArray = new DoubleCollection { 2.5, 2.5 };
            Children.Add(hexagon);
        }

        var points = new PointCollection();
        for (int i = 0; i < axes.Count; i++)
        {
            var end = Vertex(i, 68);
            var line = new Line { X1 = Width / 2, Y1 = Height / 2, X2 = end.X, Y2 = end.Y };
            line.SetResourceReference(Shape.StrokeProperty, "LineBrush");
            Children.Add(line);
            points.Add(Vertex(i, 68d * values[i] / max));
            var label = new StackPanel { Width = 84 };
            var count = new TextBlock { Text = counts == null ? "—" : values[i].ToString(),
                FontSize = 17, FontWeight = FontWeights.ExtraBold, TextAlignment = TextAlignment.Center };
            count.SetResourceReference(TextBlock.FontFamilyProperty, "NumberFontFamily");
            count.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            var name = new TextBlock { Text = axes[i].Name, FontSize = 13, FontWeight = FontWeights.Bold,
                TextAlignment = TextAlignment.Center };
            name.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            label.Children.Add(count);
            label.Children.Add(name);
            SetLeft(label, i switch { 0 or 3 => 108, 1 or 2 => 216, _ => 0 });
            SetTop(label, i switch { 0 => 10, 1 or 5 => 72, 2 or 4 => 150, _ => 211 });
            Children.Add(label);
        }
        if (counts == null) return;
        var fill = new Polygon { Points = points, Opacity = 0.28 };
        fill.SetResourceReference(Shape.FillProperty, "AccentBrush");
        Children.Add(fill);
        var outline = new Polygon { Points = points, StrokeThickness = 2.4, StrokeLineJoin = PenLineJoin.Round };
        outline.SetResourceReference(Shape.StrokeProperty, "AccentBrush");
        Children.Add(outline);
        foreach (var point in points)
        {
            var dot = new Ellipse { Width = 7, Height = 7 };
            dot.SetResourceReference(Shape.FillProperty, "AccentBrush");
            SetLeft(dot, point.X - 3.5);
            SetTop(dot, point.Y - 3.5);
            Children.Add(dot);
        }
    }
}
