using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HongxueCompanion.App.Converters;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services.PassiveCapture;

namespace HongxueCompanion.App.Controls;

internal static class EquipmentVisual
{
    internal static UIElement WithBadges(UIElement portrait, IReadOnlyList<ushort> ids,
        Func<string, Equipment?> lookup, double size)
    {
        if (ids.Count == 0) return portrait;
        var strip = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var id in ids) strip.Children.Add(Item(id, lookup, size, false));
        var box = new Viewbox { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            StretchDirection = StretchDirection.DownOnly, Child = strip };
        return new Grid { Children = { portrait, box } };
    }

    internal static void FillRack(WrapPanel rack, IReadOnlyList<ushort> ids, Func<string, Equipment?> lookup)
    {
        rack.Children.Clear();
        rack.Visibility = ids.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (ids.Count == 0) return;
        var label = new TextBlock { Text = $"装备栏 · {ids.Count}", FontSize = 11, FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 2) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        rack.Children.Add(label);
        foreach (var id in ids) rack.Children.Add(Item(id, lookup, 19, true));
    }

    internal static FrameworkElement Item(ushort id, Func<string, Equipment?> lookup, double size, bool caption)
    {
        var (name, elite) = PassiveEquipmentCatalog.Resolve(id);
        var item = lookup(name);
        var icon = new Border { Width = size, Height = size, BorderThickness = new Thickness(elite ? 1.5 : .5),
            Child = new Image { Source = LocalPathToImageConverter.LoadCached(item?.IconPath), Stretch = Stretch.UniformToFill } };
        icon.SetResourceReference(Border.BorderBrushProperty, elite ? "EliteBrush" : "LineBrush");
        icon.SetResourceReference(Border.BackgroundProperty, "TierAvatar1Brush");
        var body = new StackPanel { Orientation = Orientation.Horizontal, Tag = id, Background = Brushes.Transparent };
        body.Children.Add(icon);
        if (caption)
        {
            body.Margin = new Thickness(0, 1, 8, 2);
            var title = new TextBlock { Text = (elite ? "★ " : "") + name, FontSize = 10.5,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 0, 0) };
            title.SetResourceReference(TextBlock.ForegroundProperty, elite ? "EliteTextBrush" : "TextPrimaryBrush");
            body.Children.Add(title);
        }
        string details = name + (elite ? " · 精锐" : " · 普通");
        if (item != null) details += $" · {item.Tier} 阶\n{PassiveEquipmentCatalog.Effect(id, item)}";
        body.ToolTip = new TextBlock { Text = details, MaxWidth = 244, TextWrapping = TextWrapping.Wrap };
        ToolTipService.SetShowDuration(body, 60000);
        return body;
    }
}
