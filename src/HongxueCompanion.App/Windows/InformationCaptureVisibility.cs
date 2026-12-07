using System.Windows;

namespace HongxueCompanion.App.Windows;

// All transitions run on the window dispatcher.
internal sealed class InformationCaptureVisibility
{
    private int _captures;
    private bool _restorePanel;
    private sealed class Recording
    {
        internal Action? Restore;
    }
    private readonly AsyncLocal<Recording?> _recording = new();

    internal async Task<bool> DuringRecordingAsync(Window panel, Func<Task<bool>> record)
    {
        var session = new Recording();
        _recording.Value = session;
        try { return await record(); }
        finally
        {
            await panel.Dispatcher.InvokeAsync(() => session.Restore?.Invoke());
            _recording.Value = null;
        }
    }

    internal async Task<byte[]?> ReadFrameAsync(Window panel, OverlayWindow overlay, Func<bool> panelHidden,
        Action refreshOverlay, Func<bool> active, Func<Task<byte[]?>> readWindow, Func<Task<byte[]?>> readDesktop)
    {
        if (!active()) return null;
        var session = _recording.Value;
        if (session?.Restore == null)
        {
            var frame = await readWindow();
            if (!active()) return null;
            if (frame != null) return frame;
            if (session == null)
                return await RunAsync(panel, overlay, panelHidden, refreshOverlay, async () =>
                {
                    await Task.Delay(150);
                    return active() ? await readDesktop() : null;
                });
            await panel.Dispatcher.InvokeAsync(() =>
            {
                if (session.Restore != null) return;
                Begin(panel, overlay);
                session.Restore = () => End(panel, overlay, panelHidden(), refreshOverlay);
            });
            await Task.Delay(150);
        }
        if (!active()) return null;
        var desktop = await readDesktop();
        return active() ? desktop : null;
    }

    internal async Task<T> RunAsync<T>(Window panel, OverlayWindow overlay, Func<bool> panelHidden, Action refreshOverlay, Func<Task<T>> capture)
    {
        await panel.Dispatcher.InvokeAsync(() => Begin(panel, overlay));
        try { return await capture(); }
        finally { await panel.Dispatcher.InvokeAsync(() => End(panel, overlay, panelHidden(), refreshOverlay)); }
    }

    private void Begin(Window panel, OverlayWindow overlay)
    {
        if (++_captures != 1) return;
        _restorePanel = panel.IsVisible;
        overlay.InformationCaptureActive = true;
        overlay.Hide();
        panel.Hide();
    }

    private void End(Window panel, OverlayWindow overlay, bool panelHidden, Action refreshOverlay)
    {
        if (--_captures != 0) return;
        overlay.InformationCaptureActive = false;
        if (_restorePanel && !panelHidden) ShowPanel(panel);
        refreshOverlay();
    }

    internal void ShowPanel(Window panel)
    {
        if (_captures > 0)
        {
            _restorePanel = true;
            return;
        }
        var activate = panel.ShowActivated;
        panel.ShowActivated = false;
        try { panel.Show(); }
        finally { panel.ShowActivated = activate; }
    }
}
