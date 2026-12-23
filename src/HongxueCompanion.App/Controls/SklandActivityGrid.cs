using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.App.Controls;

public sealed class SklandActivityGrid : UniformGrid
{
    public void SetData(SklandActivityHeatmap activity)
    {
        Children.Clear();
        Rows = 7;
        Columns = activity.Weeks;
        for (int weekday = 0; weekday < Rows; weekday++)
        for (int week = 0; week < Columns; week++)
        {
            var day = activity.Days[week * Rows + weekday];
            var cell = Swatch(day.Intensity);
            cell.Margin = new Thickness(Columns == 14 ? 1.25 : 1.5);
            cell.ToolTip = $"{day.Date:yyyy-MM-dd} · {day.Games} 局 · 通关 {day.Wins} 局 · 最高叠层 {day.HighestLayer}";
            Children.Add(cell);
        }
    }

    protected override Size MeasureOverride(Size constraint)
    {
        if (Columns == 0 || double.IsInfinity(constraint.Width)) return base.MeasureOverride(constraint);
        var size = new Size(constraint.Width, constraint.Width * Rows / Columns);
        base.MeasureOverride(size);
        return size;
    }

    internal static Border Swatch(int intensity)
    {
        var cell = new Border { CornerRadius = new CornerRadius(2) };
        cell.SetResourceReference(Border.BackgroundProperty, "SectionBackgroundBrush");
        if (intensity > 0)
        {
            var fill = new Border { CornerRadius = cell.CornerRadius, Opacity = intensity * 0.25 };
            fill.SetResourceReference(Border.BackgroundProperty, "AccentSolidBrush");
            cell.Child = fill;
        }
        return cell;
    }
}

public sealed class SklandActivityLegend : StackPanel
{
    public SklandActivityLegend()
    {
        Orientation = Orientation.Horizontal;
        SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        TextBlock.SetFontSize(this, 11);
        Children.Add(new TextBlock { Text = "少" });
        for (int i = 0; i <= 4; i++)
        {
            var cell = SklandActivityGrid.Swatch(i);
            cell.Width = cell.Height = 9;
            cell.Margin = new Thickness(2, 0, 2, 0);
            Children.Add(cell);
        }
        Children.Add(new TextBlock { Text = "多" });
    }
}
