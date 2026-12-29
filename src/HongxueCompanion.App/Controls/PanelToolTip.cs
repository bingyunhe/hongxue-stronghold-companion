// Modified for ASP Assistant Arknights on 2026-11-12; see NOTICE.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Interop;
using Operator = HongxueCompanion.Core.Models.Operator;

namespace HongxueCompanion.App.Controls;

/// <summary>
/// Controls ordinary hover hints and anchors detail cards to the preferred side of their window.
/// </summary>
public static class PanelToolTip
{
    private const double Gap = 8;
    public const int CovenantInitialDelay = 250;
    public const int CovenantSwitchInterval = 800;

    private static readonly HashSet<ToolTip> OpenTips = [];
    internal static bool Enabled { get; private set; } = true;
    internal static bool PreferRight { get; private set; }

    public static readonly DependencyProperty OperatorPreviewProperty = DependencyProperty.RegisterAttached(
        "OperatorPreview", typeof(Operator), typeof(PanelToolTip), new PropertyMetadata(null, (d, e) =>
        {
            var target = (FrameworkElement)d;
            target.ToolTipOpening -= OnOperatorOpening;
            target.ToolTip = e.NewValue;
            if (e.NewValue == null) return;
            ToolTipService.SetInitialShowDelay(target, 250);
            ToolTipService.SetBetweenShowDelay(target, 0);
            ToolTipService.SetShowDuration(target, 60000);
            target.ToolTipOpening += OnOperatorOpening;
        }));

    public static Operator? GetOperatorPreview(DependencyObject owner) => (Operator?)owner.GetValue(OperatorPreviewProperty);
    public static void SetOperatorPreview(DependencyObject owner, Operator? value) => owner.SetValue(OperatorPreviewProperty, value);

    private static void OnOperatorOpening(object sender, ToolTipEventArgs e)
    {
        e.Handled = true;
        var target = (FrameworkElement)sender;
        if (!Enabled || !target.IsVisible || GetOperatorPreview(target) is not { } op) return;
        var panel = HoverDetails.FindPanel(target);
        var preview = new OperatorDetailCard(op, false, panel?.LoadoutIcons, panel?.DefaultOperatorSkill(op.Name), null);
        preview.FitToTarget(target, WindowUiScale.SourceScale(target));
        new HoverDetails().Open(target, preview);
    }

    public static readonly DependencyProperty CovenantProperty = DependencyProperty.RegisterAttached(
        "Covenant", typeof(string), typeof(PanelToolTip), new PropertyMetadata(null, (d, e) =>
        {
            if (e.NewValue is not string { Length: > 0 })
            {
                d.ClearValue(ToolTipService.ToolTipProperty);
                d.ClearValue(ToolTipService.InitialShowDelayProperty);
                d.ClearValue(ToolTipService.BetweenShowDelayProperty);
                return;
            }
            ToolTipService.SetInitialShowDelay(d, CovenantInitialDelay);
            ToolTipService.SetBetweenShowDelay(d, CovenantSwitchInterval);
            if (d is FrameworkContentElement inline) inline.SetResourceReference(FrameworkContentElement.ToolTipProperty, "PanelCovenantTip");
            else ((FrameworkElement)d).SetResourceReference(FrameworkElement.ToolTipProperty, "PanelCovenantTip");
        }));
    public static string? GetCovenant(DependencyObject owner) => (string?)owner.GetValue(CovenantProperty);
    public static void SetCovenant(DependencyObject owner, string? value) => owner.SetValue(CovenantProperty, value);

    internal static void AppendNames(TextBlock text, IEnumerable<string> names, string separator)
    {
        bool first = true;
        foreach (var name in names)
        {
            if (!first) text.Inlines.Add(new Run(separator));
            var run = new Run(name);
            SetCovenant(run, name);
            text.Inlines.Add(run);
            first = false;
        }
    }

    public static readonly DependencyProperty NoteProperty = DependencyProperty.RegisterAttached(
        "Note", typeof(string), typeof(PanelToolTip), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits));
    public static string? GetNote(DependencyObject owner) => (string?)owner.GetValue(NoteProperty);
    public static void SetNote(DependencyObject owner, string? value) => owner.SetValue(NoteProperty, value);

    public static void RegisterForAllElements()
    {
        foreach (var type in new[] { typeof(FrameworkElement), typeof(FrameworkContentElement) })
            EventManager.RegisterClassHandler(type, ToolTipService.ToolTipOpeningEvent, new ToolTipEventHandler(OnToolTipOpening));
        EventManager.RegisterClassHandler(typeof(ToolTip), ToolTip.OpenedEvent, new RoutedEventHandler((s, _) => OpenTips.Add((ToolTip)s)));
        EventManager.RegisterClassHandler(typeof(ToolTip), ToolTip.ClosedEvent, new RoutedEventHandler((s, _) => OpenTips.Remove((ToolTip)s)));
    }

    internal static void SetPreferences(bool enabled, bool right)
    {
        if (Enabled == enabled && PreferRight == right) return;
        HoverDetails.Current?.Close();
        Enabled = enabled;
        PreferRight = right;
        foreach (var tip in OpenTips.ToArray())
            if (tip.PlacementTarget is not { } target || Window.GetWindow(target) is not TrackingGuideWindow)
                tip.IsOpen = false;
    }

    private static void OnToolTipOpening(object sender, ToolTipEventArgs e)
    {
        var source = (DependencyObject)sender;
        var host = source;
        while (host is FrameworkContentElement) host = LogicalTreeHelper.GetParent(host);
        if (host is not FrameworkElement owner) return;
        var window = Window.GetWindow(owner);
        if (!Enabled && window is not TrackingGuideWindow) { e.Handled = true; return; }
        var value = ToolTipService.GetToolTip(source);
        if (value is HoverDetails details && GetCovenant(source) is { Length: > 0 } name)
        {
            e.Handled = true;
            var panel = window;
            while (panel != null && panel is not SidePanelWindow) panel = panel.Owner;
            var item = (panel as SidePanelWindow)?.PlannerVm?.CovenantDetails.FirstOrDefault(c => c.Name == name);
            var template = (DataTemplate)owner.FindResource(item is null ? "CovenantNameOnly" : "ScrollableCovenantDetails");
            details.Open(owner, (object?)item ?? name, template, GetNote(source), (IInputElement)source);
        }
        else if (window is not TrackingGuideWindow && value is ToolTip tip) Configure(tip);
    }

    internal static CustomPopupPlacement[] Sides(FrameworkElement window, Point origin, Size popup)
    {
        // WPF passes the measured popup and expects placements in device pixels.
        var corner = window.PointToScreen(new Point());
        var opposite = window.PointToScreen(new Point(window.ActualWidth, window.ActualHeight));
        var work = User32.GetMonitorGeometry((int)origin.X, (int)origin.Y).WorkArea;
        var y = ClampTop(origin.Y, popup.Height, corner.Y, opposite.Y, work.Top, work.Bottom) - origin.Y;
        var gap = Gap * VisualTreeHelper.GetDpi(window).DpiScaleX;
        var left = corner.X - origin.X - gap - popup.Width;
        var right = opposite.X - origin.X + gap;
        return [new(new Point(PreferRight ? right : left, y), PopupPrimaryAxis.Vertical),
                new(new Point(PreferRight ? left : right, y), PopupPrimaryAxis.Vertical)];
    }

    internal static double ClampTop(double trigger, double height, double windowTop, double windowBottom, double workTop, double workBottom)
    {
        var lastTop = Math.Max(workTop, Math.Min(windowBottom, workBottom) - height);
        var firstTop = Math.Min(lastTop, Math.Max(workTop, windowTop));
        return Math.Clamp(trigger, firstTop, lastTop);
    }

    private static void Configure(ToolTip tip)
    {
        if (tip.Placement is not (PlacementMode.Left or PlacementMode.Custom)) return;
        tip.Placement = PlacementMode.Custom;
        tip.HorizontalOffset = 0;
        tip.VerticalOffset = 0;
        tip.CustomPopupPlacementCallback = (popupSize, _, _) =>
        {
            if (tip.PlacementTarget is not FrameworkElement { IsVisible: true, ActualWidth: > 0 } target ||
                Window.GetWindow(target) is not { } anchor)
                return [new CustomPopupPlacement(new Point(-popupSize.Width - Gap, 0), PopupPrimaryAxis.Horizontal)];
            return Sides(anchor, target.PointToScreen(new Point()), popupSize);
        };
    }
}
