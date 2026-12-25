using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.App.Views;

public partial class ShopMarkerRow : UserControl
{
    private static readonly string[] Stages = ["前期", "中期", "后期", "成型"];
    private static readonly string[] Targets = [.. Stages, "自定义阶段", "必抓装备", "备选/过渡装备", "全部追踪装备"];
    private static readonly string[] Colours = ["#4CAF50", "#FF9800", "#D32F2F", "#C2185B", "#7B41CC", "#2365C4", "#007F87", "#374151"];

    internal ShopMarkerRow(ShopMarkerSettings settings, ShopMarkerStyle style, string title, Action changed)
    {
        InitializeComponent();
        Title.Text = title;
        Toggle.IsChecked = style.Enabled;
        AutomationProperties.SetName(Toggle, $"显示{title}标记");
        if (style is ShopMarkerRule rule)
        {
            Target.ItemsSource = Targets;
            var preset = Array.IndexOf(Stages, rule.Stage);
            Target.SelectedIndex = rule.BindTarget == ShopMarkerTarget.Stage && preset >= 0
                ? preset : Stages.Length + (int)rule.BindTarget;
            Stage.Visibility = Target.SelectedIndex == Stages.Length ? Visibility.Visible : Visibility.Collapsed;
            Stage.Text = preset < 0 ? rule.Stage : "";
            Target.SelectionChanged += (_, _) =>
            {
                var index = Target.SelectedIndex;
                rule.BindTarget = (ShopMarkerTarget)Math.Max(0, index - Stages.Length);
                Stage.Visibility = index == Stages.Length ? Visibility.Visible : Visibility.Collapsed;
                rule.Stage = index < Stages.Length ? Stages[index] : index == Stages.Length ? Stage.Text : "";
                changed();
            };
            Stage.TextChanged += (_, _) => { rule.Stage = Stage.Text; changed(); };
        }
        else
        {
            Actions.Visibility = Target.Visibility = Visibility.Collapsed;
        }

        Icon.ItemsSource = new[] { "对勾", "五角星", "菱形", "箭头" };
        Icon.SelectedIndex = (int)style.Icon;
        Label.Text = style.Label;
        Icon.Visibility = settings.Mode == ShopMarkerMode.Icon ? Visibility.Visible : Visibility.Collapsed;
        Label.Visibility = settings.Mode == ShopMarkerMode.Text ? Visibility.Visible : Visibility.Collapsed;
        Toggle.Click += (_, _) => { style.Enabled = Toggle.IsChecked == true; Update(); };
        Icon.SelectionChanged += (_, _) => { style.Icon = (ShopMarkerIcon)Icon.SelectedIndex; Update(); };
        Label.TextChanged += (_, _) => { style.Label = Label.Text; Update(); };
        Label.LostFocus += (_, _) => Label.Text = style.Label;

        foreach (var colour in Colours)
        {
            var swatch = new Button
            {
                Style = (Style)FindResource("Colour"), ToolTip = colour,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colour))
            };
            AutomationProperties.SetName(swatch, $"{title} {colour}");
            swatch.Click += (_, _) => { style.Color = colour; Update(); };
            Palette.Children.Add(swatch);
        }
        Refresh();

        void Update()
        {
            changed();
            Refresh();
        }

        void Refresh()
        {
            Sample.Child = new ShopMarkerBadge(settings.Resolve(style)) { Opacity = style.Enabled ? 1 : .45 };
            for (int i = 0; i < Colours.Length; i++)
            {
                var swatch = (Button)Palette.Children[i];
                if (Colours[i].Equals(style.Color, StringComparison.OrdinalIgnoreCase))
                    swatch.SetResourceReference(BorderBrushProperty, "TextPrimaryBrush");
                else swatch.BorderBrush = Brushes.Transparent;
            }
        }
    }
}
