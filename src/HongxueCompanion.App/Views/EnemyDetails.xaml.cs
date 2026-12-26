using System.Windows;
using System.Windows.Controls;
using HongxueCompanion.App.Controls;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.App.Views;

internal sealed record EnemyBounties(CodexBounty[] Entries)
{
    private static readonly Lazy<Dictionary<string, EnemyBounties>> All = new(() =>
        CodexBounty.Load().GroupBy(b => b.Title).ToDictionary(g => g.Key, g => new EnemyBounties(g.ToArray())));

    public static EnemyBounties? Find(string name) => All.Value.GetValueOrDefault(name);
}

public partial class EnemyDetails : ContentControl
{
    public EnemyDetails() => InitializeComponent();

    internal static Border RouteEnemyChip(FrameworkElement owner, string name, SpawnCount? count, bool bounty,
        bool leader = false, bool compact = false, string? currentMode = null)
    {
        var rewards = bounty ? EnemyBounties.Find(name) : null;
        var boss = bounty ? null : EnemyCatalog.Default.FindBoss(name);
        leader |= boss != null;
        var profile = EnemyCatalog.Default.Find(name);
        object? model = (object?)rewards ?? (object?)boss ?? profile;
        var icon = rewards?.Entries[0].Icon ?? boss?.IconPath ?? profile?.IconPath;
        var content = new DockPanel();
        var chip = new Border { Style = (Style)owner.FindResource(compact ? "ForecastEnemyLabel" : "RouteEnemyChip"),
            Child = content, MaxWidth = compact ? double.PositiveInfinity : 202 };
        var ink = bounty ? "WarningTextBrush" : leader ? "AccentBrush" : "TextPrimaryBrush";
        if (bounty || leader)
        {
            chip.SetResourceReference(Border.BorderBrushProperty, ink);
            chip.SetResourceReference(Border.BackgroundProperty, bounty ? "WarningTintBrush" : "AccentSoftBrush");
        }
        if (!compact)
            content.Children.Add(new Avatar { Width = 20, Height = 20, Source = icon, Text = name, Small = true, Margin = new Thickness(0, 0, 5, 0) });
        if (count != null)
        {
            var quantity = new TextBlock { Text = $"×{count}", FontSize = 11, FontWeight = FontWeights.SemiBold };
            quantity.SetResourceReference(TextBlock.ForegroundProperty, ink);
            FrameworkElement badge = quantity;
            if (!compact)
            {
                badge = new Border { Child = quantity, CornerRadius = new CornerRadius(6), Padding = new Thickness(5, 1, 5, 1) };
                badge.SetResourceReference(Border.BackgroundProperty, "CardBackgroundBrush");
            }
            badge.VerticalAlignment = VerticalAlignment.Center;
            badge.Margin = new Thickness(compact ? 2 : 5, 0, 0, 0);
            DockPanel.SetDock(badge, Dock.Right);
            content.Children.Add(badge);
        }
        var label = new TextBlock { Text = name, FontSize = compact ? 11 : 11.5, VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = compact ? TextWrapping.NoWrap : TextWrapping.Wrap,
            TextTrimming = compact ? TextTrimming.CharacterEllipsis : TextTrimming.None,
            FontWeight = leader ? FontWeights.Bold : FontWeights.Normal };
        label.SetResourceReference(TextBlock.ForegroundProperty, ink);
        content.Children.Add(label);
        if (model != null)
        {
            chip.ToolTip = name;
            chip.ToolTipOpening += (_, e) =>
            {
                e.Handled = true;
                Open(chip, model, currentMode);
            };
        }
        return chip;
    }

    internal static void Open(FrameworkElement owner, object model, string? currentMode = null)
    {
        var tip = (HoverDetails)owner.FindResource("CatalogueDetailsTip");
        if (model is BossInfo boss)
        {
            var details = new BossDetails(boss);
            details.Health.CurrentMode = currentMode;
            model = details;
        }
        tip.Open(owner, new EnemyDetails { Content = model });
    }
}
