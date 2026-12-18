using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Interop;

namespace HongxueCompanion.App.Controls;

// Let ToolTipService handle the initial delay, then use a hit-testable popup without taking mouse capture.
public sealed class HoverDetails : ContentControl
{
    private readonly Popup popup = new() { AllowsTransparency = true, StaysOpen = true, Placement = PlacementMode.Custom };
    private readonly DispatcherTimer closeTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private Window? window;
    private IInputElement? trigger;
    internal static HoverDetails? Current { get; private set; }
    internal event EventHandler? Closed;

    public HoverDetails()
    {
        FontWeight = FontWeights.Normal;
        Focusable = false;
        Background = Brushes.Transparent;
        popup.Child = this;
        MouseEnter += CancelClose;
        MouseLeave += ScheduleClose;
        closeTimer.Tick += (_, _) =>
        {
            closeTimer.Stop();
            if (!IsMouseOver && trigger?.IsMouseOver != true) Close();
        };
    }

    public FrameworkElement? PlacementTarget => popup.PlacementTarget as FrameworkElement;
    internal bool IsOpen => popup.IsOpen;
    internal PlacementMode Placement => popup.Placement;

    internal void Open(FrameworkElement target, object model, DataTemplate? template = null, string? note = null,
        IInputElement? source = null)
    {
        Current?.Close();
        if (!target.IsVisible || Window.GetWindow(target) is not { } owner ||
            !PanelToolTip.Enabled && owner is not TrackingGuideWindow) return;
        Current = this;
        window = owner;
        window.Deactivated += OnDeactivated;
        window.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnOwnerScroll));
        popup.PlacementTarget = target;
        popup.CustomPopupPlacementCallback = (size, _, _) => PanelToolTip.Sides(owner, target.PointToScreen(new Point()), size);
        trigger = source ?? target;
        trigger.MouseEnter += CancelClose;
        trigger.MouseLeave += ScheduleClose;
        target.Unloaded += OnUnloaded;
        target.IsVisibleChanged += OnVisibilityChanged;
        target.DataContextChanged += OnTargetChanged;

        var origin = target.PointToScreen(new Point());
        var work = User32.GetMonitorGeometry((int)origin.X, (int)origin.Y).WorkArea;
        var dpi = VisualTreeHelper.GetDpi(target);
        var scale = WindowUiScale.SourceScale(target);
        MaxWidth = work.Width / dpi.DpiScaleX / scale;
        MaxHeight = Math.Min(700, work.Height / dpi.DpiScaleY / scale);
        LayoutTransform = new ScaleTransform(scale, scale);
        Tag = note;
        PanelToolTip.SetNote(this, note);
        ContentTemplate = template;
        DataContext = template == null ? target.DataContext : model;
        Content = model;
        popup.IsOpen = true;
    }

    internal void Close()
    {
        closeTimer.Stop();
        if (PlacementTarget is not { } target) return;
        trigger!.MouseEnter -= CancelClose;
        trigger.MouseLeave -= ScheduleClose;
        trigger = null;
        target.Unloaded -= OnUnloaded;
        target.IsVisibleChanged -= OnVisibilityChanged;
        target.DataContextChanged -= OnTargetChanged;
        window!.Deactivated -= OnDeactivated;
        window.RemoveHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnOwnerScroll));
        Current = null;
        popup.IsOpen = false;
        popup.CustomPopupPlacementCallback = null;
        popup.PlacementTarget = null;
        window = null;
        ContentTemplate = null;
        Content = DataContext = Tag = null;
        PanelToolTip.SetNote(this, null);
        Closed?.Invoke(this, EventArgs.Empty);
    }

    private void OnOwnerScroll(object sender, ScrollChangedEventArgs e)
    {
        if (!IsMouseOver && (e.VerticalChange != 0 || e.HorizontalChange != 0) &&
            e.OriginalSource is ScrollViewer scroller && scroller.IsAncestorOf(PlacementTarget)) Close();
    }

    private void CancelClose(object sender, MouseEventArgs e) => closeTimer.Stop();
    private void ScheduleClose(object sender, MouseEventArgs e) => closeTimer.Start();
    private void OnUnloaded(object sender, RoutedEventArgs e) => Close();
    private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false) Close();
    }
    private void OnTargetChanged(object sender, DependencyPropertyChangedEventArgs e) => Close();
    private void OnDeactivated(object? sender, EventArgs e) => Close();

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e) => ForwardWheel(this, e);

    internal static void ForwardWheel(DependencyObject root, MouseWheelEventArgs e)
    {
        e.Handled = true;
        if (FindScroll(root, e.Delta) is { } scroll)
        {
            const double pixelsPerNotch = 48;
            scroll.ScrollToVerticalOffset(scroll.VerticalOffset - pixelsPerNotch * e.Delta / Mouse.MouseWheelDeltaForOneLine);
        }
    }

    private static ScrollViewer? FindScroll(DependencyObject parent, int delta)
    {
        if (parent is UIElement { IsVisible: false }) return null;
        if (parent is ScrollViewer scroll && (delta < 0 ? scroll.VerticalOffset < scroll.ScrollableHeight : scroll.VerticalOffset > 0))
            return scroll;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            if (FindScroll(VisualTreeHelper.GetChild(parent, i), delta) is { } child) return child;
        return null;
    }
}
