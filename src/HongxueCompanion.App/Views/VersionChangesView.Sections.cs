using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using HongxueCompanion.App.Controls;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.App.Views;

public partial class VersionChangesView
{
    private void RenderSections(StackPanel panel, VersionComparison comparison)
    {
        var entry = comparison.Entry;
        var all = VersionSection.Compare(comparison).ToArray();
        var sections = all.Where(s => s.Before != null || s.Selected != null).ToArray();
        bool removed = comparison.Status == "后续移出";
        bool Show(VersionSection section) => section.Changed || !removed && section.ChangedLater;
        string current = $"当前（{comparison.CurrentName}）";
        foreach (var section in sections.Where(s => s.Kind == VersionSectionKind.Property && Show(s)))
        {
            bool inHeader = entry.Category == "干员" && entry.Change != "调整" &&
                section.Label is "阶位" or "核心盟约" or "附加盟约" or "默认技能" or "默认模组";
            if (!inHeader) panel.Children.Add(PropertyRow(section));
            if (!removed && section.ChangedLater)
                panel.Children.Add(ComparisonBox(current, "AccentBrush",
                    [Plain(section.Label + "  " + (section.Current?.Body ?? "已移出"))]));
        }

        bool traits = entry.Category == "干员";
        var ranks = sections.Where(s => s.Kind == VersionSectionKind.Rank && (traits || Show(s))).ToArray();
        if (ranks.Any(Show)) RenderRanks(panel, ranks, removed ? null : current, traits);

        var effects = sections.Where(s => s.Kind is not (VersionSectionKind.Property or VersionSectionKind.Rank)).ToArray();
        foreach (var section in effects.Where(Show))
            RenderEffect(panel, section, entry, removed ? null : current);

        foreach (var added in all.Where(s => s.Before == null && s.Selected == null && s.Current != null))
            panel.Children.Add(ComparisonBox(current, "AccentBrush", [Plain($"{added.Label}  {CurrentBody(added)}")]));
        if (removed && sections.Any(s => s.ChangedLater))
            panel.Children.Add(ComparisonBox(current, "AccentBrush", [Plain("已移出")]));
        if (entry.Category is not ("盟约" or "策略") || entry.Change != "调整") return;
        var same = effects.Where(s => !Show(s)).Select(s => s.Label switch
        {
            "拖拽使用" => "拖拽主动技能",
            "点击使用" => "点击主动技能",
            _ => s.Label
        }).ToArray();
        if (same.Length == 0) return;
        var hint = Label($"{string.Join("与", same)}未变动 · 悬停查看完整{entry.Category}", "TextSecondaryBrush");
        hint.FontWeight = FontWeights.Normal;
        hint.Margin = new Thickness(2, 5, 0, 0);
        panel.Children.Add(hint);
    }

    private static Border PropertyRow(VersionSection section)
    {
        var row = new WrapPanel();
        var label = Label(section.Label, "TextSecondaryBrush");
        label.VerticalAlignment = VerticalAlignment.Center;
        label.Margin = new Thickness(0, 0, 7, 0);
        row.Children.Add(label);
        if (section.Before != null && section.Selected != null && section.Changed)
        {
            row.Children.Add(Value(section.Before.Body, true));
            var arrow = Label(" → ", "TextSecondaryBrush");
            arrow.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(arrow);
            row.Children.Add(Value(section.Selected.Body, false));
        }
        else row.Children.Add(Plain((section.Selected ?? section.Before)?.Body ?? "无"));
        return Frame(row, Rail(section));

        static Border Value(string text, bool deleted)
        {
            bool empty = text == "无";
            var label = Label(text, empty ? "TextSecondaryBrush" : deleted ? "DangerBrush" : "SuccessTextBrush");
            label.FontSize = 11.5;
            label.FontWeight = deleted ? FontWeights.SemiBold : FontWeights.Bold;
            if (deleted)
            {
                var pen = new Pen { Thickness = 1.25, StartLineCap = PenLineCap.Square, EndLineCap = PenLineCap.Square };
                BindingOperations.SetBinding(pen, Pen.BrushProperty, new Binding(nameof(label.Foreground)) { Source = label });
                label.TextDecorations = [new TextDecoration
                {
                    Location = TextDecorationLocation.Strikethrough, Pen = pen, PenThicknessUnit = TextDecorationUnit.Pixel
                }];
            }
            var chip = new Border { Child = label, Padding = new Thickness(5, 1, 5, 1) };
            chip.SetResourceReference(Border.BackgroundProperty, empty ? "NeutralTintBrush" :
                deleted ? "DangerSoftBrush" : "SuccessTintBrush");
            chip.SetResourceReference(Border.CornerRadiusProperty, "ControlSmallCornerRadius");
            return chip;
        }
    }

    private static string? Rail(VersionSection section) =>
        section.Before == null ? "SuccessBrush" : section.Selected == null ? "DangerBrush" : null;

    private sealed record MergedRank(string Text, IReadOnlyList<InlineDiffPart> Parts);

    private void RenderRanks(StackPanel panel, VersionSection[] ranks, string? current, bool traits)
    {
        var normal = traits ? ranks.FirstOrDefault(s => s.Label == "普通") : null;
        var elite = traits ? ranks.FirstOrDefault(s => s.Label == "精锐") : null;
        var before = Merge(normal?.Before, elite?.Before);
        var selected = Merge(normal?.Selected, elite?.Selected);
        bool later = current != null && ranks.Any(s => s.ChangedLater);
        var latest = later ? Merge(normal?.Current, elite?.Current, normal?.Selected?.Heading ?? "") : null;
        bool rewrite = ranks.Any(s => s.IsRewrite);
        bool inline = (before != null || ranks.All(s => s.Before == null)) &&
                      (selected != null || ranks.All(s => s.Selected == null));
        bool legend = latest != null || (rewrite ? before != null || selected != null : inline);
        var box = new StackPanel();
        Grid.SetIsSharedSizeScope(box, true);
        string heading = Heading(ranks[0]);
        if (heading != "" || rewrite || legend)
        {
            var header = new DockPanel();
            if (rewrite || legend)
            {
                string tagText = heading == "" ? "效果重做" : "特质重做";
                var tag = Label(rewrite ? tagText : "", "TextSecondaryBrush");
                if (rewrite && legend) tag.FontSize = 10;
                if (legend)
                {
                    tag.Inlines.Add(new Run(rewrite ? " · 普通 " : "普通 "));
                    tag.Inlines.Add(EliteRun("(精锐)"));
                }
                tag.Margin = new Thickness(4, 0, 0, 0);
                DockPanel.SetDock(tag, Dock.Right);
                header.Children.Add(tag);
            }
            header.Children.Add(Label(heading, "TextSecondaryBrush"));
            box.Children.Add(header);
        }

        if (rewrite)
        {
            box.Children.Add(ComparisonBox("原效果", "DangerBrush", before != null ? [MergedBody(before)] :
                ranks.Where(s => s.Before != null).Select(s => Rank(s.Label, Plain(s.Before!.Body)))));
            box.Children.Add(ComparisonBox("现效果", "SuccessBrush", selected != null ? [MergedBody(selected)] :
                ranks.Where(s => s.Selected != null).Select(s => Rank(s.Label, Plain(s.Selected!.Body)))));
        }
        else if (inline)
        {
            box.Children.Add(MergedBody(selected ?? before!, before?.Text));
        }
        else
        {
            foreach (var section in ranks)
                box.Children.Add(Rank(section.Label, InlineBody(section.Before?.Body, section.Selected?.Body)));
        }
        if (later)
            box.Children.Add(ComparisonBox(current!, "AccentBrush", latest != null ? [MergedBody(latest)] :
                ranks.Where(s => traits || s.ChangedLater).Select(s => Rank(s.Label, Plain(CurrentBody(s))))));
        panel.Children.Add(Frame(box, Rail(ranks[0])));

        static MergedRank? Merge(VersionValue? a, VersionValue? b, string? selectedHeading = null)
        {
            if (a == null || b == null || a.Heading != b.Heading) return null;
            var prefix = selectedHeading != null && a.Heading != "" && a.Heading != selectedHeading
                ? a.Heading + " · " : "";
            var parts = InlineDiffFormatter.Format(prefix + a.Body, prefix + b.Body);
            return parts == null ? null : new(string.Concat(parts.Select(p => p.Text)), parts);
        }
    }

    private static TextBlock MergedBody(MergedRank rank, string? before = null)
    {
        var body = InlineBody(before ?? rank.Text, rank.Text, rank.Parts);
        body.FontSize = 11.5;
        body.Margin = new Thickness(0, 3, 0, 0);
        return body;
    }

    private static Run EliteRun(string text)
    {
        var run = new Run(text) { FontWeight = FontWeights.Bold };
        run.SetResourceReference(TextElement.ForegroundProperty, "EliteTextBrush");
        return run;
    }

    private Grid Rank(string label, TextBlock body)
    {
        body.FontSize = 11.5;
        var row = new Grid { Margin = new Thickness(0, 3, 0, 0) };
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto, SharedSizeGroup = "RankLabel" });
        row.ColumnDefinitions.Add(new());
        var rank = Badge(label, label);
        rank.Padding = label == "精锐" ? new Thickness(3, 0, 3, 0) : new Thickness(4, 1, 4, 1);
        rank.Margin = new Thickness(0, 1, 6, 0);
        rank.VerticalAlignment = VerticalAlignment.Top;
        rank.Child.SetValue(TextElement.FontSizeProperty, 10d);
        row.Children.Add(rank);
        Grid.SetColumn(body, 1);
        row.Children.Add(body);
        return row;
    }

    private static string Heading(VersionSection section)
    {
        string old = section.Before?.Heading ?? "";
        string next = section.Selected?.Heading ?? "";
        if (old.Length == 0) return next;
        if (next.Length == 0) return old;
        if (old.Replace("不同的【", "不同【") == next.Replace("不同的【", "不同【")) return next;
        return $"{old} → {next}";
    }

    private static string CurrentBody(VersionSection section) => section.Current == null ? "已移出" :
        section.Current.Heading != "" && section.Current.Heading != section.Selected?.Heading
            ? $"{section.Current.Heading} · {section.Current.Body}" : section.Current.Body;

    private sealed class HeaderRadius : IValueConverter
    {
        public static readonly HeaderRadius Instance = new();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            // WPF centers the 1 DIP frame stroke on its radius. Only round the two inner top corners.
            double radius = Math.Max(0, ((CornerRadius)value).TopLeft - .5);
            return new CornerRadius(radius, radius, 0, 0);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }

    private void RenderEffect(StackPanel panel, VersionSection section, VersionChange entry, string? current)
    {
        var old = section.Before?.Body;
        var next = section.Selected?.Body;
        var box = new StackPanel();
        var frame = Frame(box, Rail(section), padded: false);
        string heading = Heading(section);
        bool elite = section.Kind is VersionSectionKind.Party or VersionSectionKind.Stack;
        bool upgrade = section.Kind == VersionSectionKind.Upgrade;
        if (section.Kind == VersionSectionKind.Base && heading == "") heading = "基础效果";
        if (section.Kind == VersionSectionKind.Effect && heading == "" && section.Label != "效果")
            heading = section.Label;
        if (heading != "")
        {
            var title = new DockPanel();
            if (section.Kind is VersionSectionKind.Base or VersionSectionKind.Party)
            {
                var tier = Badge(elite ? "Ⅱ" : "Ⅰ", elite ? "精锐" : "当前");
                tier.Margin = new Thickness(0, 0, 5, 0);
                title.Children.Add(tier);
            }
            title.Children.Add(Label(heading, elite ? "EliteTextBrush" : upgrade ? "AccentBrush" : "TextSecondaryBrush"));
            var strip = new Border { Child = title, Padding = new Thickness(8, 4, 8, 4) };
            strip.SetBinding(Border.CornerRadiusProperty, new Binding(nameof(Border.CornerRadius))
            {
                Source = frame, Converter = HeaderRadius.Instance
            });
            strip.SetResourceReference(Border.BackgroundProperty, elite ? "EliteTintBrush" :
                upgrade ? "AccentSoftBrush" : "NeutralTintBrush");
            box.Children.Add(strip);
        }

        var content = new StackPanel { Margin = new Thickness(8, 5, 8, 6) };
        box.Children.Add(content);
        if (section.IsRewrite)
        {
            content.Children.Add(ComparisonBox("原效果", "DangerBrush", [Plain(old!)]));
            content.Children.Add(ComparisonBox("现效果", "SuccessBrush", [Plain(next!)]));
        }
        else if (entry.Category == "盟约" && old != null && next != null)
        {
            string[] a = TooltipTextFormatter.SplitClauses(old), b = TooltipTextFormatter.SplitClauses(next);
            for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
            {
                if (i > 0)
                {
                    var divider = new Line { X2 = 1, Height = 1, Stretch = System.Windows.Media.Stretch.Fill,
                        Margin = new Thickness(0, 6, 0, 6), StrokeDashArray = [3, 3], Opacity = .25 };
                    divider.SetResourceReference(Shape.StrokeProperty, "TextSecondaryBrush");
                    content.Children.Add(divider);
                }
                var line = InlineBody(a.ElementAtOrDefault(i), b.ElementAtOrDefault(i));
                if (a.ElementAtOrDefault(i) == b.ElementAtOrDefault(i))
                    line.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                content.Children.Add(line);
            }
        }
        else content.Children.Add(InlineBody(old, next));
        if (current != null && section.ChangedLater)
            content.Children.Add(ComparisonBox(current, "AccentBrush", [Plain(CurrentBody(section))]));
        if (entry.Kind == "敌方强化")
        {
            frame.Margin = new Thickness(0, 4, 0, 0);
            content.Margin = new Thickness(6, 2, 6, 2);
        }
        if (elite || upgrade)
            frame.SetResourceReference(Border.BorderBrushProperty, elite ? "EliteBrush" : "AccentBorderBrush");
        panel.Children.Add(frame);
    }

    private static Border Frame(UIElement child, string? rail, bool padded = true)
    {
        var frame = new Border
        {
            Margin = new Thickness(0, 7, 0, 0), Padding = padded ? new Thickness(8, 5, 8, 5) : default,
            BorderThickness = new Thickness(1)
        };
        frame.SetResourceReference(Border.CornerRadiusProperty, "RowCornerRadius");
        frame.SetResourceReference(Border.BackgroundProperty, "SectionBackgroundBrush");
        frame.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        if (rail == null)
        {
            frame.Child = child;
            return frame;
        }
        var stripe = new Border { BorderThickness = new Thickness(3, 0, 0, 0), Child = child };
        stripe.SetResourceReference(Border.BorderBrushProperty, rail);
        stripe.Padding = frame.Padding;
        frame.Padding = new Thickness(0);
        frame.Child = stripe;
        return frame;
    }

    private static Border ComparisonBox(string title, string rail, IEnumerable<UIElement> rows)
    {
        var body = new StackPanel();
        Grid.SetIsSharedSizeScope(body, true);
        body.Children.Add(Label(title, rail == "SuccessBrush" ? "SuccessTextBrush" : rail));
        foreach (var row in rows) body.Children.Add(row);
        var frame = new Border
        {
            Child = body, Padding = new Thickness(6, 0, 0, 0), Margin = new Thickness(0, 6, 0, 0),
            BorderThickness = new Thickness(3, 0, 0, 0)
        };
        frame.SetResourceReference(Border.BorderBrushProperty, rail);
        return frame;
    }

    private static TextBlock Body()
    {
        var body = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, LineHeight = 19 };
        body.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        return body;
    }

    private static TextBlock Plain(string value)
    {
        var body = Body();
        TooltipText.AppendWithBadges(body, value, comparing: false);
        return body;
    }

    private static Run Caption(string value)
    {
        var run = new Run(value) { FontWeight = FontWeights.SemiBold };
        run.SetResourceReference(TextElement.ForegroundProperty, "TextSecondaryBrush");
        return run;
    }

    private static TextBlock InlineBody(string? old, string? next, IReadOnlyList<InlineDiffPart>? merged = null)
    {
        if (old == null || next == null) return Plain(next ?? old ?? "无");
        var body = Body();
        int offset = 0;
        var left = old.Split('\n');
        var right = next.Split('\n');
        for (int i = 0; i < Math.Max(left.Length, right.Length); i++)
        {
            if (i > 0)
            {
                body.Inlines.Add(new LineBreak());
                offset++;
            }
            var parts = VersionComparison.Diff(left.ElementAtOrDefault(i) ?? "", right.ElementAtOrDefault(i) ?? "");
            for (int j = 0; j < parts.Count; j++)
            {
                var part = parts[j];
                if (part.Kind == DiffKind.Equal)
                {
                    AppendEqual(body, part.Text, merged, offset);
                    offset += part.Text.Length;
                    continue;
                }
                // Thin spaces belong to the presentation only. Keep the diff and the original strings intact.
                if (j > 0 && IsHan(parts[j - 1].Text[^1])) body.Inlines.Add(new Run("\u2009"));
                bool paired = part.Kind == DiffKind.Delete && j + 1 < parts.Count && parts[j + 1].Kind == DiffKind.Insert;
                string replacement = paired ? parts[++j].Text : "";
                AppendChange(body, part.Text, part.Kind == DiffKind.Delete);
                if (part.Kind == DiffKind.Insert) offset += part.Text.Length;
                if (paired)
                {
                    bool shortPair = part.Text.Length + replacement.Length <= 16;
                    body.Inlines.Add(Caption(shortPair ? "\u00A0→\u00A0" : " →\u00A0"));
                    AppendChange(body, replacement, false);
                    offset += replacement.Length;
                }
                if (j + 1 < parts.Count && IsHan(parts[j + 1].Text[0])) body.Inlines.Add(new Run("\u2009"));
            }
        }
        return body;

        static bool IsHan(char c) => c is >= '\u3400' and <= '\u9fff';
    }

    // Use formatter positions so literal parentheses and formulae never acquire elite styling.
    private static void AppendEqual(TextBlock body, string text, IReadOnlyList<InlineDiffPart>? merged, int offset)
    {
        int start = 0;
        if (merged != null)
        {
            int index = -offset;
            foreach (var part in merged)
            {
                if (index >= text.Length) break;
                if (part.IsElite && index >= 0 && index + part.Text.Length <= text.Length)
                {
                    TooltipText.AppendWithBadges(body, text[start..index], comparing: true);
                    body.Inlines.Add(new Run("\u2060"));
                    body.Inlines.Add(EliteRun(part.Text));
                    start = index + part.Text.Length;
                }
                index += part.Text.Length;
            }
        }
        TooltipText.AppendWithBadges(body, text[start..], comparing: merged != null);
    }

    private static void AppendChange(TextBlock body, string text, bool deleted)
    {
        var run = new Run(text) { FontWeight = deleted ? FontWeights.SemiBold : FontWeights.Bold };
        if (deleted) run.TextDecorations = TextDecorations.Strikethrough;
        run.SetResourceReference(TextElement.ForegroundProperty, deleted ? "DangerBrush" : "SuccessTextBrush");
        run.SetResourceReference(TextElement.BackgroundProperty, deleted ? "DangerSoftBrush" : "SuccessTintBrush");
        if (text.Contains("×层数") && text.Length <= 22)
            run.Text = string.Join("\u2060", text.ToCharArray());
        else if (text.Length <= 16 && text.Contains('('))
            run.Text = text.Replace("(", "\u2060(");
        body.Inlines.Add(run);
    }
}
