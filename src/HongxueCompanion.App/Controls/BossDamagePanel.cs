using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using HongxueCompanion.Core.Services.PassiveCapture;
using static HongxueCompanion.Core.Services.PassiveCapture.BossDamageReport;

namespace HongxueCompanion.App.Controls;

public sealed class BossDamagePanel : StackPanel
{
    private readonly StackPanel overview = new();
    private readonly StackPanel rows = new();
    private readonly ListBox filter = Selector("含队友 Top3", "仅看我方");
    private readonly Button more = new();
    private bool expanded;
    internal BossDamageReport? Report { get; private set; }
    public int CompactLimit { get; set; }

    public BossDamagePanel()
    {
        Children.Add(overview);
        Children.Add(filter);
        Children.Add(rows);
        Children.Add(more);
        filter.Margin = new Thickness(0, 3, 0, 5);
        filter.SelectionChanged += (_, _) => { expanded = false; RenderRows(); };
        more.SetResourceReference(StyleProperty, "SmallActionButton");
        more.Click += (_, _) => { expanded = !expanded; RenderRows(); };
    }

    internal static ListBox Selector(string first, string second)
    {
        var result = new ListBox { Items = { first, second }, SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Right };
        result.SetResourceReference(StyleProperty, "SegmentedListBox");
        result.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "BossDamageSegment");
        return result;
    }

    private static string ColorKey(byte seat) => seat switch
    {
        1 => "Tier3Brush", 2 => "Tier6Brush", 3 => "Tier2Brush", _ => "Tier4Brush"
    };

    private static string Amount(long? value) => value switch
    {
        null => "—", >= 10000 => $"{value / 10000d:0.#}万", _ => value.Value.ToString()
    };

    private static TextBlock Label(string text, string key = "TextPrimaryBrush", bool bold = false)
    {
        var result = new TextBlock { Text = text, FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
        result.SetResourceReference(TextBlock.ForegroundProperty, key);
        return result;
    }

    private static Border Mark(string key, double width, double height)
    {
        var mark = new Border { Width = width, Height = height, Margin = new Thickness(0, 0, 4, 0) };
        mark.SetResourceReference(Border.BackgroundProperty, key);
        return mark;
    }

    private static Border Badge(string text, string foreground, string? background, string? outline = null)
    {
        var label = Label(text, foreground, true);
        label.FontSize = 10;
        label.HorizontalAlignment = HorizontalAlignment.Center;
        var badge = new Border { Child = label, VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(4, 1, 4, 2), CornerRadius = new CornerRadius(6) };
        if (background != null) badge.SetResourceReference(Border.BackgroundProperty, background);
        if (outline != null)
        {
            badge.BorderThickness = new Thickness(1);
            badge.SetResourceReference(Border.BorderBrushProperty, outline);
        }
        return badge;
    }

    private static void Right(DockPanel panel, FrameworkElement child)
    {
        child.Margin = new Thickness(4, 0, 0, 0);
        DockPanel.SetDock(child, Dock.Right);
        panel.Children.Add(child);
    }

    internal void Reset()
    {
        Report = null;
        overview.Children.Clear();
        rows.Children.Clear();
    }

    internal void Show(BossDamageReport report)
    {
        if (ReferenceEquals(Report, report)) return;
        if (Report?.Round != report.Round)
        {
            filter.SelectedIndex = 0;
            expanded = false;
        }
        Report = report;
        overview.Children.Clear();
        var header = new DockPanel();
        if (CompactLimit == 0)
        {
            Right(header, Badge(report.Defeated ? "已击杀" : report.RemainHp.HasValue ? "未击杀 · " + report.Remaining : "未击杀",
                report.Defeated ? "SuccessTextBrush" : "WarningTextBrush", report.Defeated ? "SuccessTintBrush" : "WarningTintBrush"));
        }
        var title = new WrapPanel { VerticalAlignment = VerticalAlignment.Center,
            ToolTip = $"{report.BossName} · 已削 {report.Dealt?.ToString() ?? "—"} / {report.MaxHp?.ToString() ?? "—"}" };
        if (CompactLimit == 0) title.Children.Add(Label(report.BossName + " · ", bold: true));
        title.Children.Add(Label($"已削 {Amount(report.Dealt)} / {Amount(report.MaxHp)}", bold: true));
        header.Children.Add(title);
        overview.Children.Add(header);

        var bar = new Grid { Height = 6, Margin = new Thickness(0, 5, 0, 5) };
        bar.SetResourceReference(BackgroundProperty, "NeutralSurfaceBrush");
        var legend = new UniformGrid { Columns = 2 };
        double observed = report.Seats.Sum(s => (double)s.Damage.GetValueOrDefault());
        double portion = report.MaxHp > 0 ? Math.Min(1, (report.Dealt ?? 0) / (double)report.MaxHp.Value) : 0;
        foreach (var seat in report.Seats)
        {
            var color = report.Solo ? "AccentSolidBrush" : ColorKey(seat.Seat);
            double share = report.Solo ? portion : observed > 0 ? portion * (seat.Damage ?? 0) / observed : 0;
            bar.ColumnDefinitions.Add(new() { Width = new GridLength(share, GridUnitType.Star) });
            var segment = Mark(color, double.NaN, 6);
            segment.Margin = new Thickness(0);
            Grid.SetColumn(segment, bar.ColumnDefinitions.Count - 1);
            bar.Children.Add(segment);
            if (report.Solo) continue;
            bool self = seat.Seat == report.OwnSeat;
            var cell = new DockPanel { Height = 20, Margin = new Thickness(0, 0, 5, 0) };
            cell.Children.Add(Mark(color, 7, 7));
            Right(cell, Label(report.SeatShare(seat), bold: true));
            var value = Label((self ? $"我（{seat.Seat}席）" : $"{seat.Seat}席 ") + Amount(seat.Damage),
                self ? "AccentBrush" : "TextPrimaryBrush", self);
            value.TextTrimming = TextTrimming.CharacterEllipsis;
            cell.ToolTip = $"{seat.Seat}席 · {seat.Damage?.ToString() ?? "—"} · {report.SeatShare(seat)}";
            cell.Children.Add(value);
            legend.Children.Add(cell);
        }
        bar.ColumnDefinitions.Add(new() { Width = new GridLength(1 - portion, GridUnitType.Star) });
        overview.Children.Add(bar);
        if (!report.Solo) overview.Children.Add(legend);
        filter.Visibility = report.Solo ? Visibility.Collapsed : Visibility.Visible;
        RenderRows();
    }

    private void RenderRows()
    {
        if (Report is not { } report) return;
        rows.Children.Clear();
        bool mine = !report.Solo && filter.SelectedIndex == 1;
        var units = report.Units.Where(u => !mine || u.IsSelf).ToArray();
        bool fold = CompactLimit > 0 && units.Length > CompactLimit;
        more.Visibility = fold ? Visibility.Visible : Visibility.Collapsed;
        more.Content = expanded ? "收起明细" : $"展开全部 {units.Length} 项";
        filter.ToolTip = mine ? "占我方总伤害" : "占首领总血量";
        foreach (var unit in units.Take(fold && !expanded ? CompactLimit : units.Length))
        {
            int? total = report.Seats.First(s => s.Seat == unit.Seat).Damage;
            string boss = Share(unit.Damage, report.MaxHp), own = Share(unit.Damage, total);
            string percent = mine ? own : boss;
            string key = report.Solo ? "AccentSolidBrush" : ColorKey(unit.Seat);
            var row = new Grid { MinHeight = 23, Margin = new Thickness(0, 0, 0, 3),
                ToolTip = $"{unit.Seat}席 · {unit.Name} · {unit.Damage:N0}\n占首领血量 {boss} · 占{(unit.IsSelf ? "我方" : "该席")}总伤 {own}" };
            double fraction = (mine ? total : report.MaxHp) is > 0 and int n ? Math.Min(1, (double)unit.Damage / n) : 0;
            var fill = new Grid();
            fill.ColumnDefinitions.Add(new() { Width = new GridLength(fraction, GridUnitType.Star) });
            fill.ColumnDefinitions.Add(new() { Width = new GridLength(1 - fraction, GridUnitType.Star) });
            var tint = new Border { Opacity = 0.13 };
            tint.SetResourceReference(Border.BackgroundProperty, key);
            fill.Children.Add(tint);
            row.Children.Add(fill);
            var line = new DockPanel { Margin = new Thickness(0, 0, 3, 0) };
            line.Children.Add(Mark(key, 3, double.NaN));
            if (!report.Solo && !mine)
            {
                var seat = unit.IsSelf ? Badge("我", "OnAccentBrush", "AccentBrush")
                    : Badge($"{unit.Seat}席", "TextPrimaryBrush", null, key);
                seat.Width = 29;
                seat.Margin = new Thickness(0, 0, 4, 0);
                line.Children.Add(seat);
            }
            var share = Label(unit.Damage == 0 ? "未命中" : percent, bold: true);
            share.TextAlignment = TextAlignment.Right;
            share.MinWidth = 34;
            Right(line, share);
            if (unit.Damage != 0)
            {
                var amount = Label(Amount(unit.Damage));
                amount.SetResourceReference(TextBlock.FontFamilyProperty, "NumberFontFamily");
                amount.FontSize = 12;
                Right(line, amount);
            }
            if (!report.Solo && unit.TopRank is int rank)
                Right(line, Badge($"Top{rank}", "EliteTextBrush", "EliteTintBrush"));
            var name = Label((unit.IsElite ? "★ " : "") + unit.Name, bold: unit.IsSelf);
            name.TextWrapping = TextWrapping.Wrap;
            line.Children.Add(name);
            row.Children.Add(line);
            rows.Children.Add(row);
        }
    }
}
