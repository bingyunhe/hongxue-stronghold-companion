using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.App.Controls;

public sealed class StrategyBlocksConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        TooltipTextFormatter.SplitStrategy(value as string ?? "");

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public static class TooltipText
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(TooltipText), new PropertyMetadata(null, (d, e) =>
            Render((TextBlock)d, e.NewValue as string ?? "")));

    public static string? GetText(TextBlock block) => (string?)block.GetValue(TextProperty);
    public static void SetText(TextBlock block, string? value) => block.SetValue(TextProperty, value);

    public static readonly DependencyProperty BountyProperty = DependencyProperty.RegisterAttached(
        "Bounty", typeof(string), typeof(TooltipText), new PropertyMetadata(null, (d, e) =>
            Render((TextBlock)d, e.NewValue as string ?? "", true)));

    public static string? GetBounty(TextBlock block) => (string?)block.GetValue(BountyProperty);
    public static void SetBounty(TextBlock block, string? value) => block.SetValue(BountyProperty, value);

    public static readonly DependencyProperty TermsProperty = DependencyProperty.RegisterAttached(
        "Terms", typeof(string), typeof(TooltipText), new PropertyMetadata(null, (d, e) =>
        {
            var block = (TextBlock)d;
            block.Inlines.Clear();
            AppendWithBadges(block, e.NewValue as string ?? "", comparing: false, allTerms: true);
        }));

    public static string? GetTerms(TextBlock block) => (string?)block.GetValue(TermsProperty);
    public static void SetTerms(TextBlock block, string? value) => block.SetValue(TermsProperty, value);

    public static readonly DependencyProperty AbilityProperty = DependencyProperty.RegisterAttached(
        "Ability", typeof(BossAbility), typeof(TooltipText), new PropertyMetadata(null, (d, e) =>
        {
            var block = (TextBlock)d;
            block.Inlines.Clear();
            if (e.NewValue is not BossAbility ability) return;
            if (ability.SkillName != null)
            {
                var skill = new Run(ability.SkillName) { FontWeight = FontWeights.Bold };
                skill.SetResourceReference(TextElement.ForegroundProperty, ability.IsHidden ? "EliteTextBrush" : "AccentBrush");
                block.Inlines.Add(skill);
            }
            AppendWithBadges(block, ability.Body, comparing: false, allTerms: true);
        }));

    public static BossAbility? GetAbility(TextBlock block) => (BossAbility?)block.GetValue(AbilityProperty);
    public static void SetAbility(TextBlock block, BossAbility? value) => block.SetValue(AbilityProperty, value);

    internal static void Render(TextBlock block, string text, bool bounty = false)
    {
        block.Inlines.Clear();
        foreach (var segment in TooltipTextFormatter.Split(text, bounty))
            AppendRun(block, segment);
    }

    internal static void AppendWithBadges(TextBlock block, string text, bool comparing, bool allTerms = false)
    {
        foreach (var segment in TooltipTextFormatter.Split(text))
        {
            if (allTerms ? segment.IsTerm : segment.IsTrigger)
            {
                var label = new TextBlock
                {
                    Text = segment.Text[1..^1], FontSize = 10, FontWeight = FontWeights.Bold, LineHeight = 16,
                    // Center aligns the inline box. The 10 DIP glyphs sit higher than the surrounding 12 DIP text.
                    RenderTransform = new TranslateTransform(0, 2)
                };
                label.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
                var badge = new Border
                {
                    Child = label, Padding = new Thickness(4, 0, 4, 0),
                    Margin = new Thickness(0, 0, 4, 0), CornerRadius = new CornerRadius(3)
                };
                badge.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
                block.Inlines.Add(new InlineUIContainer(badge) { BaselineAlignment = BaselineAlignment.Center });
            }
            else if (comparing && !segment.Text.StartsWith('【'))
                block.Inlines.Add(new Run(segment.Text));
            else
                AppendRun(block, segment);
        }
    }

    private static void AppendRun(TextBlock block, TooltipSegment segment)
    {
        var run = new Run(segment.Text);
        if (segment.Highlight != TooltipHighlight.None)
        {
            run.SetResourceReference(TextElement.ForegroundProperty, segment.Highlight switch
            {
                TooltipHighlight.Danger => "DangerBrush",
                TooltipHighlight.Note => "TextSecondaryBrush",
                TooltipHighlight.Condition or TooltipHighlight.Formula => "TextPrimaryBrush",
                _ => "AccentBrush"
            });
            if (segment.Highlight == TooltipHighlight.Note) run.FontSize = 11;
            else run.FontWeight = FontWeights.Bold;
        }
        block.Inlines.Add(run);
    }
}
