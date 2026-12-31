using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HongxueCompanion.App.Controls;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Tests.Views;

internal static class AvatarStripAssertions
{
    public static void CheckNameTier(Avatar avatar, IEnumerable<TextBlock> labels, double size)
    {
        Assert.Null(avatar.Badge);
        Assert.Null(avatar.Clip);
        Assert.Equal(new CornerRadius(0), avatar.CornerRadius);
        Assert.All(avatar.Children.OfType<Border>(), b => Assert.Null(b.Clip));
        var ring = Assert.Single(avatar.Children.OfType<System.Windows.Shapes.Rectangle>());
        Assert.Equal(0, ring.RadiusX);
        Assert.Equal(0, ring.RadiusY);
        var tier = Assert.Single(labels, t => t.Style == avatar.FindResource("OperatorNameTier"));
        var op = Assert.IsType<Operator>(tier.DataContext);
        Assert.Equal(avatar.Text, op.Name);
        Assert.True(tier.IsVisible);
        Assert.Equal(op.IsTierPending ? "待定" : "ⅠⅡⅢⅣⅤⅥ"[op.Tier - 1].ToString(), tier.Text);
        Assert.Same(avatar.FindResource($"Tier{op.Tier}Brush"), tier.Foreground);
        Assert.Equal(FontWeights.Bold, tier.FontWeight);
        Assert.Equal(size, tier.FontSize);
        Assert.Equal(VerticalAlignment.Bottom, tier.VerticalAlignment);
        Assert.Equal(new Thickness(3, 0, 0, 1), tier.Margin);
        Assert.Null(tier.Background);
        var row = Assert.IsType<DockPanel>(tier.Parent);
        var name = Assert.Single(row.Children.OfType<TextBlock>(), t => t.Text == avatar.Text);
        Assert.InRange(tier.TranslatePoint(new Point(), name).X - name.ActualWidth, 2, 4);
        var tierBottom = tier.TranslatePoint(new Point(0, tier.ActualHeight), name).Y;
        Assert.InRange(name.ActualHeight - tierBottom, 0, 2);
        Assert.True(tier.ActualWidth > 0);
        Assert.True(tier.TranslatePoint(new Point(tier.ActualWidth, 0), row).X <= row.ActualWidth + 0.5);
    }

    public static void Check(FrameworkElement[] items, int columns, int size = 34, int gap = 2)
    {
        var panel = Assert.IsType<WrapPanel>(VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(items[0])));
        Assert.Equal(items.Length, panel.Children.Count);
        for (int i = 0; i < items.Length; i++)
        {
            var item = items[i];
            Assert.Equal(new Size(size, size), item.RenderSize);
            Assert.Equal(new Thickness(0, 0, gap, gap), item.Margin);
            var position = item.TranslatePoint(new Point(), panel);
            Assert.Equal(i % columns * (size + gap), position.X, 0.1);
            Assert.Equal(i / columns * (size + gap), position.Y, 0.1);
            Assert.True(position.X + item.ActualWidth <= panel.ActualWidth + 0.1);
        }
    }
}
