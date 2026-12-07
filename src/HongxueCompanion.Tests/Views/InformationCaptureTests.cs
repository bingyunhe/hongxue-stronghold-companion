using System.Windows;
using System.Windows.Threading;
using HongxueCompanion.App.Windows;

namespace HongxueCompanion.Tests.Views;

public partial class ThemeAndHighlightTests
{
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, uint attribute, out int value, uint size);

    [Fact]
    public Task EmptyOverlayBecomesAnOccluderWhileDrawing() => ui.RunAsync(() =>
    {
        var overlay = new OverlayWindow { Left = -10000, Top = -10000, Width = 120, Height = 80 };
        overlay.ShowForGame();
        var hwnd = new System.Windows.Interop.WindowInteropHelper(overlay).Handle;
        bool IsCloaked()
        {
            overlay.UpdateLayout();
            overlay.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal(0, DwmGetWindowAttribute(hwnd, 14, out var cloaked, sizeof(int)));
            return (cloaked & 1) != 0; // DWM_CLOAKED_APP
        }
        Assert.True(IsCloaked());
        overlay.ShowBanTimedMessageOverlay("capture fixture");
        Assert.False(IsCloaked());
        overlay.HideBanTimedMessageOverlay();
        Assert.True(IsCloaked());
    }, nameof(EmptyOverlayBecomesAnOccluderWhileDrawing));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task OverlappingInformationCapturesRestoreOnlyAfterLastExit(bool hideAtEnd) => ui.RunAsync(() =>
    {
        var panel = new Window { ShowActivated = false, ShowInTaskbar = false, Left = -10000, Top = -10000, Width = 8, Height = 8 };
        var overlay = new OverlayWindow { ShowActivated = false, ShowInTaskbar = false, Left = -10000, Top = -10000, Width = 8, Height = 8 };
        panel.Show();
        overlay.ShowForGame();
        var visibility = new InformationCaptureVisibility();
        int refreshes = 0;
        bool hidden = false;
        Task Start(Task<bool> work) => visibility.RunAsync(panel, overlay, () => hidden, () =>
        {
            refreshes++;
            if (!hidden) overlay.ShowForGame();
        }, () => work);
        void Await(Task work)
        {
            var frame = new DispatcherFrame();
            work.GetAwaiter().OnCompleted(() => panel.Dispatcher.BeginInvoke(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            work.GetAwaiter().GetResult();
        }
        var outer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var inner = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var a = Start(outer.Task);
        var b = Start(inner.Task);
        panel.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        outer.SetException(new System.IO.IOException("capture failed"));
        Assert.Throws<System.IO.IOException>(() => Await(a));
        visibility.ShowPanel(panel);
        overlay.ShowForGame();
        Assert.False(panel.IsVisible);
        Assert.False(overlay.IsVisible);
        Assert.Equal(0, refreshes);
        hidden = hideAtEnd;
        inner.SetCanceled();
        Assert.ThrowsAny<OperationCanceledException>(() => Await(b));
        Assert.Equal(!hidden, panel.IsVisible);
        Assert.Equal(!hidden, overlay.IsVisible);
        Assert.Equal(1, refreshes);
    }, nameof(OverlappingInformationCapturesRestoreOnlyAfterLastExit));

    [Theory]
    [InlineData(false, false, false, 0)]
    [InlineData(false, true, true, 0)]
    [InlineData(true, false, true, 1)]
    [InlineData(true, true, true, 0)]
    public void InformationCaptureFocusRequiresManualIntent(bool manual, bool focused, bool allowed, int expectedActivations)
    {
        int activations = 0;
        IntPtr game = 11;
        bool result = HongxueCompanion.App.App.CanCaptureInformation(game, manual, () => focused ? game : 22,
            target => { Assert.Equal(game, target); activations++; return true; });
        Assert.Equal(allowed, result);
        Assert.Equal(expectedActivations, activations);
    }
}
