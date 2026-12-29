using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Interop;

namespace HongxueCompanion.App.Controls;

internal sealed class PinnedDetails : Window
{
    internal static PinnedDetails? Current { get; private set; }
    internal FrameworkElement Target { get; }
    private readonly Decorator frame;

    internal static PinnedDetails? Open(FrameworkElement target, FrameworkElement card)
    {
        if (!target.IsVisible || Window.GetWindow(target) is not { IsLoaded: true, IsVisible: true } owner ||
            owner.WindowState == WindowState.Minimized) return null;
        HoverDetails.Current?.Close();
        Current?.Close();
        var details = new PinnedDetails(owner, target, card);
        Current = details;
        details.Show();
        details.Follow();
        return details;
    }

    private PinnedDetails(Window owner, FrameworkElement target, FrameworkElement card)
    {
        FontWeight = FontWeights.Normal;
        Target = target;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Owner = owner;
        Left = owner.Left;
        Top = owner.Top;
        Content = frame = new Decorator { Child = card };
        Fit();
        owner.LocationChanged += OnOwnerChanged;
        owner.SizeChanged += OnOwnerChanged;
        owner.DpiChanged += OnOwnerChanged;
        owner.StateChanged += OnStateChanged;
        owner.PreviewKeyDown += OnKey;
        target.Unloaded += OnUnloaded;
        target.IsVisibleChanged += OnVisibilityChanged;
        target.DataContextChanged += OnTargetChanged;
        PreviewKeyDown += OnKey;
        SizeChanged += (_, _) => Follow();
        DpiChanged += (_, _) => Follow();
        Closed += (_, _) =>
        {
            owner.LocationChanged -= OnOwnerChanged;
            owner.SizeChanged -= OnOwnerChanged;
            owner.DpiChanged -= OnOwnerChanged;
            owner.StateChanged -= OnStateChanged;
            owner.PreviewKeyDown -= OnKey;
            target.Unloaded -= OnUnloaded;
            target.IsVisibleChanged -= OnVisibilityChanged;
            target.DataContextChanged -= OnTargetChanged;
            frame.Child = null;
            Current = null;
        };
    }

    private void Fit()
    {
        var origin = Target.PointToScreen(new Point());
        var work = User32.GetMonitorGeometry((int)origin.X, (int)origin.Y).WorkArea;
        var dpi = VisualTreeHelper.GetDpi(Target);
        var scale = WindowUiScale.SourceScale(Target);
        if (frame.LayoutTransform.Value.M11 != scale) frame.LayoutTransform = new ScaleTransform(scale, scale);
        frame.MaxWidth = work.Width / dpi.DpiScaleX / scale;
        frame.MaxHeight = work.Height / dpi.DpiScaleY / scale;
        if (frame.Child is OperatorDetailCard card)
            card.FitToWorkArea(new Size(work.Width, work.Height), dpi, scale);
    }

    private void OnOwnerChanged(object? sender, EventArgs e)
    {
        if (!Target.IsVisible) return;
        Fit();
        Follow();
    }

    private void Follow()
    {
        if (!IsVisible || !Target.IsVisible || Owner is not { WindowState: not WindowState.Minimized } owner) return;
        // Sides and the native window rectangle both use device pixels, including on secondary monitors.
        var handle = new WindowInteropHelper(this).Handle;
        var rect = User32.ReadWindowRect(handle);
        var origin = Target.PointToScreen(new Point());
        var work = User32.GetMonitorGeometry((int)origin.X, (int)origin.Y).WorkArea;
        var sides = PanelToolTip.Sides(owner, origin, new Size(rect.Width, rect.Height));
        double x = origin.X + sides[0].Point.X;
        double other = origin.X + sides[1].Point.X;
        double Overflow(double left) => Math.Max(0, work.Left - left) + Math.Max(0, left + rect.Width - work.Right);
        if (Overflow(other) < Overflow(x)) x = other;
        int left = Math.Clamp((int)Math.Round(x), work.Left, Math.Max(work.Left, work.Right - rect.Width));
        int top = (int)Math.Round(origin.Y + sides[0].Point.Y);
        User32.SetWindowBounds(handle, new RECT { Left = left, Top = top, Right = left + rect.Width, Bottom = top + rect.Height });
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (Owner.WindowState == WindowState.Minimized) Close();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => Close();
    private void OnTargetChanged(object sender, DependencyPropertyChangedEventArgs e) => Close();
    private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false) Close();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || TextBoxClear.CanClearSearch(e.OriginalSource)) return;
        e.Handled = true;
        Close();
    }

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e) => HoverDetails.ForwardWheel(frame, e);
}
