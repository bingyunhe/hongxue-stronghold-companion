using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace HongxueCompanion.App.Windows;

internal static class ReleaseNoteLinks
{
    private const string QqInvite = "https://qm.qq.com/q/x5Z2uPdJRK";
    private const string QqClient = "mqqapi://card/show_pslcard?src_type=internal&version=1&uin=1104531618&card_type=group&source=qrcode";
    private const string MirrorDownload = "https://mirrorchyan.com/zh/projects?rid=hongxue-stronghold-companion";
    private static readonly Regex InlinePattern = new(
        @"\[([^\]\r\n]+)\]\(([^()\s]+)\)|\*\*([^*\r\n]+)\*\*|`([^`\r\n]+)`", RegexOptions.NonBacktracking);

    public static void Open(string address)
    {
        using var process = Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
    }

    public static void RenderBlocks(Panel container, string notes, Action<string> openAddress, Action<string> showError,
        double fontSize = 12, double lineHeight = 20)
    {
        container.Children.Clear();
        var lines = notes.ReplaceLineEndings("\n").Split('\n').Where(line => !string.IsNullOrWhiteSpace(line)).ToArray();
        var parent = container;
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (i == 0 && line.StartsWith("# ", StringComparison.Ordinal)) continue;

            var heading = line.StartsWith("## ", StringComparison.Ordinal) ? line[3..].TrimStart() : line;
            if (heading is "新增" or "修改" or "修复")
            {
                parent = container;
                container.Children.Add(SectionLabel(heading));
                continue;
            }
            if (heading == "下载与使用")
            {
                parent = new StackPanel();
                container.Children.Add(Card(parent, 8));
                var title = Paragraph(11, 18, secondary: true);
                title.Text = heading;
                title.FontWeight = FontWeights.SemiBold;
                parent.Children.Add(title);
                continue;
            }
            if (line.Contains($"]({QqInvite})", StringComparison.Ordinal) && i + 1 < lines.Length
                && lines[i + 1].Contains($"]({MirrorDownload})", StringComparison.Ordinal))
            {
                var links = Paragraph(fontSize, lineHeight);
                Render(links, line + "\n" + lines[++i].Trim(), openAddress, showError);
                container.Children.Add(Card(links, 7));
                continue;
            }

            bool secondary = parent != container;
            var text = Paragraph(secondary ? 11 : fontSize, secondary ? 18 : lineHeight, secondary);
            if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith('•'))
            {
                bool nested = lines[i].StartsWith("  ", StringComparison.Ordinal) || lines[i].StartsWith('\t');
                var row = new Grid { Margin = new Thickness(nested ? 16 : 0, 0, 0, 5) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var bullet = Paragraph(text.FontSize, text.LineHeight, secondary);
                bullet.Text = nested ? "◦" : "•";
                bullet.TextAlignment = TextAlignment.Center;
                row.Children.Add(bullet);
                Grid.SetColumn(text, 1);
                row.Children.Add(text);
                Render(text, line[1..].TrimStart(), openAddress, showError);
                parent.Children.Add(row);
                continue;
            }

            text.Margin = new Thickness(0, 5, 0, 0);
            Render(text, heading, openAddress, showError);
            parent.Children.Add(text);
        }
    }

    private static TextBlock Paragraph(double fontSize, double lineHeight, bool secondary = false)
    {
        var text = new TextBlock { FontSize = fontSize, LineHeight = lineHeight, TextWrapping = TextWrapping.Wrap };
        text.SetResourceReference(TextBlock.ForegroundProperty, secondary ? "TextSecondaryBrush" : "TextPrimaryBrush");
        return text;
    }

    private static Border SectionLabel(string heading)
    {
        var (foreground, background) = heading switch
        {
            "新增" => ("SuccessTextBrush", "SuccessTintBrush"),
            "修改" => ("AccentBrush", "AccentSoftBrush"),
            _ => ("WarningTextBrush", "WarningTintBrush")
        };
        var label = new TextBlock { Text = heading, FontSize = 11, FontWeight = FontWeights.SemiBold };
        label.SetResourceReference(TextBlock.ForegroundProperty, foreground);
        var badge = new Border
        {
            Child = label, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(0, 10, 0, 6)
        };
        SetSoftBackground(badge, background);
        return badge;
    }

    private static Border Card(UIElement child, double verticalPadding)
    {
        var card = new Border
        {
            Child = child, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, verticalPadding, 10, verticalPadding), Margin = new Thickness(0, 10, 0, 0)
        };
        card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        SetSoftBackground(card, "SectionBackgroundBrush");
        return card;
    }

    private static void SetSoftBackground(Border border, string key)
    {
        // 终端浅色下原底色会使链接和新增标签对比度不足。Clone 保留主题颜色绑定，透明度只作用于底色。
        if (border.TryFindResource(key) is SolidColorBrush brush)
        {
            var background = brush.Clone();
            background.Opacity = .75;
            border.Background = background;
        }
    }

    public static void Render(TextBlock target, string notes, Action<string> openAddress, Action<string> showError)
    {
        target.Inlines.Clear();
        int start = 0;
        foreach (Match match in InlinePattern.Matches(notes))
        {
            var url = match.Groups[2].Value;
            if (url.Length > 0 && url != QqInvite && url != MirrorDownload) continue;
            if (match.Index > start) target.Inlines.Add(new Run(notes[start..match.Index]));
            start = match.Index + match.Length;
            if (match.Groups[3].Success)
            {
                target.Inlines.Add(new Bold(new Run(match.Groups[3].Value)));
                continue;
            }
            if (match.Groups[4].Success)
            {
                var code = new Run(match.Groups[4].Value) { FontWeight = FontWeights.SemiBold };
                code.SetResourceReference(Run.ForegroundProperty, "TextPrimaryBrush");
                target.Inlines.Add(code);
                continue;
            }
            var link = new Hyperlink(new Run(match.Groups[1].Value)) { NavigateUri = new Uri(url) };
            link.SetResourceReference(Hyperlink.ForegroundProperty, "AccentBrush");
            link.Click += (_, _) =>
            {
                try
                {
                    if (url == QqInvite)
                    {
                        try { openAddress(QqClient); return; }
                        catch (Win32Exception) { /* QQ 协议不可用，转到腾讯邀请页。 */ }
                    }
                    openAddress(url);
                }
                catch (Win32Exception)
                {
                    showError(url == QqInvite
                        ? "无法打开邀请页，可在 QQ 中搜索群号 1104531618。"
                        : $"无法打开默认浏览器，请手动访问 {url}");
                }
            };
            target.Inlines.Add(link);
        }
        if (start < notes.Length) target.Inlines.Add(new Run(notes[start..]));
    }
}
