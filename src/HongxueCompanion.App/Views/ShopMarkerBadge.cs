using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.App.Views;

internal sealed class ShopMarkerBadge : Border
{
    internal ResolvedShopMarker Marker { get; }

    internal ShopMarkerBadge(ResolvedShopMarker marker)
    {
        Marker = marker;
        IsHitTestVisible = false;
        Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(marker.Color));
        BorderBrush = Brushes.White;
        BorderThickness = new Thickness(1.5);
        Height = 27;

        if (marker.Mode == ShopMarkerMode.Text)
        {
            CornerRadius = new CornerRadius(6);
            Padding = new Thickness(6, 0, 6, 0);
            Child = new TextBlock
            {
                Text = marker.Label, FontSize = 14, FontWeight = FontWeights.Bold, Foreground = Brushes.White,
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
            };
            Measure(new Size(double.PositiveInfinity, Height));
            Width = Math.Max(Height, DesiredSize.Width);
        }
        else
        {
            Width = Height;
            CornerRadius = new CornerRadius(Height / 2);
            Child = new System.Windows.Shapes.Path
            {
                Width = 16, Height = 16, Fill = Brushes.White, Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Data = Geometry.Parse(marker.Icon switch
                {
                    ShopMarkerIcon.Star => "M8,0 L10.4,5.2 16,6 12,10 13,16 8,13 3,16 4,10 0,6 5.6,5.2 Z",
                    ShopMarkerIcon.Diamond => "M8,0 L15,8 8,16 1,8 Z",
                    ShopMarkerIcon.Arrow => "M5,0 H11 V8 H16 L8,16 0,8 H5 Z",
                    _ => "M0,6 L2.5,3.5 6,7 13.5,0 16,2.5 6,12 Z"
                })
            };
        }
        // Keep the white glyph legible on light custom colours.
        Child.Effect = new DropShadowEffect { BlurRadius = 3, ShadowDepth = 0, Opacity = .85 };
    }
}
