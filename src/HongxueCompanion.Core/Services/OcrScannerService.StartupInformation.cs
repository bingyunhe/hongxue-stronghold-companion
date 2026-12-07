using System.Drawing;
using HongxueCompanion.Core.Interop;

namespace HongxueCompanion.Core.Services;

public partial class OcrScannerService
{
    public bool StartupInformationEnabled { get; init; }
    public Func<Task<bool>>? RecordStartupInformationAsync { get; set; }
    private volatile bool _startupOpportunityConsumed;
    private volatile bool _startupCancelled;
    public void CancelStartupInformation() => _startupCancelled = true;

    internal async Task<bool> TryStartupInformationAsync(byte[] observed,
        GameConnectionService? connection, int run, long capture)
    {
        if (!StartupInformationEnabled || _startupOpportunityConsumed || _startupCancelled ||
            connection is null ||
            RecordStartupInformationAsync is not { } record || EconomyReader is not { } economy) return false;
        var result = await OpenAndRecordInformationAsync(observed, connection, run, capture, economy,
            () => Task.FromResult(_captureScreen()), record, startup: true, onCovered: message => InformationCaptureStatus?.Invoke(message));
        return result.Attempted;
    }

    public async Task<bool> RecordInformationFromSceneAsync(Func<Task<byte[]?>> beginCapture,
        Func<Task<byte[]?>> captureCurrent, Func<Task<bool>> record, Action<string>? onCovered = null)
    {
        var waiting = System.Diagnostics.Stopwatch.StartNew();
        while (Interlocked.CompareExchange(ref _scanning, 1, 0) != 0)
        {
            if (_disposed || waiting.ElapsedMilliseconds >= 6000) return false;
            await Task.Delay(35);
        }
        try
        {
            if (await beginCapture() is not { } observed) return await record();
            var connection = _getConnection?.Invoke();
            if (InformationControl(observed, false) is null)
            {
                if (connection is { IsAdb: false } && onCovered != null && EconomyReader is { } reader)
                {
                    var (width, height) = ImageBytes.GetDimensions(observed);
                    var capture = connection.CaptureRevision;
                    var scale = Math.Min(width / 1434d, height / 807d);
                    int lensX(int x) => (int)((width - 1434 * scale) / 2 + x * scale);
                    int y = (int)((height - 807 * scale) / 2 + 28 * scale);
                    if (CoverAt(connection, new(lensX(412), y), new(width, height), capture) is { } owner &&
                        CoverAt(connection, new(lensX(378), y), new(width, height), capture) == owner &&
                        (await reader.ReadPreparationAsync(observed, width, height)).IsPreparation &&
                        !await _informationDetector.IsInformationScreenAsync(observed, width, height) &&
                        IsCurrentCapture(connection, capture))
                    {
                        onCovered($"蓝色按钮区域被{owner}遮挡，请移开窗口后重新录入。");
                        return false;
                    }
                }
                return await record();
            }
            if (connection == null || EconomyReader is not { } economy) return false;
            var result = await OpenAndRecordInformationAsync(observed, connection, RunRevision,
                connection.CaptureRevision, economy, captureCurrent, record, startup: false, onCovered: onCovered);
            return result.Attempted ? result.Recorded : await record();
        }
        finally { Interlocked.Exchange(ref _scanning, 0); }
    }

    private async Task<(bool Attempted, bool Recorded)> OpenAndRecordInformationAsync(byte[] observed,
        GameConnectionService connection, int run, long capture, ShopEconomyReader economy,
        Func<Task<byte[]?>> captureCurrent, Func<Task<bool>> record, bool startup, Action<string>? onCovered = null)
    {
        // For an explicit request the fresh lens and preparation HUD supersede a
        // previously observed opening page before the next background scan clears it.
        var dialogEpoch = DesktopDialogEpoch;
        bool Current() => (connection.IsAdb || (dialogEpoch & 1) == 0 && DesktopDialogEpoch == dialogEpoch) && !_disposed && (!startup || !_startupCancelled && !_banScreenActive) && !_pauseBanScreenDetection &&
            RunRevision == run && IsCurrentCapture(connection, capture);
        if (!Current() || InformationControl(observed, false) is null || await captureCurrent() is not { } fresh ||
            InformationControl(fresh, false) is not { } lens) return (false, false);
        var currentHud = await economy.ReadPreparationAsync(fresh, lens.Size.Width, lens.Size.Height);
        // A compact round badge may evade OCR. The ready button is visible only on the preparation board.
        if (!currentHud.IsPreparation || currentHud.Round == null)
        {
            var size = lens.Size;
            var ready = await _ocrEngine.RecognizeRegionAsync(fresh, size.Width * 84 / 100, size.Height / 10,
                size.Width * 16 / 100, size.Height / 10);
            if (!ready.Any(t => t.Text.Replace(" ", "").Contains("准备就绪"))) return (false, false);
        }
        if (!Current() || startup && _startupOpportunityConsumed) return (false, false);
        var round = currentHud.Round;
        _startupOpportunityConsumed = true;
        var sample = RecognitionDiagnostics.Samples.Begin(startup ? "中途启动录入" : "对局中手动录入", round);
        void Step(string message, byte[]? image = null)
        {
            RecognitionDiagnostics.Samples.Step(sample, message, image);
            AppLogger.Info("StartupInfo", $"round={round} {message}");
        }
        var opened = SendCapturedClick(connection, lens.Point, lens.Size, capture);
        Step($"蓝色放大镜 {lens.Point} · {opened}", fresh);
        if (opened == ClickResult.Covered && !connection.IsAdb)
        {
            var owner = CoverAt(connection,lens.Point,lens.Size,capture) ?? "遮挡窗口";
            onCovered?.Invoke($"蓝色按钮被遮挡，请移开{owner}后重新录入。");
        }
        if (opened != ClickResult.Sent) return (true, false);

        for (int attempt = 0; attempt < 4; attempt++)
        {
            await Task.Delay(200);
            if (!Current()) return (true, false);
            if (await captureCurrent() is not { } modal || InformationControl(modal, true) is not { } close ||
                !await _informationDetector.IsInformationScreenAsync(modal, close.Size.Width, close.Size.Height)) continue;
            if (!Current()) return (true, false);
            Step("已打开对局信息", modal);
            if (!await record()) { Step("未完整录入，保留信息页"); return (true, false); }
            if (!Current() || await captureCurrent() is not { } latest || InformationControl(latest, true) is not { } target ||
                !await _informationDetector.IsInformationScreenAsync(latest, target.Size.Width, target.Size.Height) || !Current())
            { Step("关闭前未确认当前信息页"); return (true, true); }
            var closed = SendCapturedClick(connection, target.Point, target.Size, capture);
            Step($"关闭对局信息 {target.Point} · {closed}", latest);
            if (closed == ClickResult.Covered && !connection.IsAdb)
            {
                var owner = CoverAt(connection,target.Point,target.Size,capture) ?? "遮挡窗口";
                onCovered?.Invoke($"对局信息已录入，关闭按钮被遮挡。请移开{owner}后关闭信息页。");
            }
            if (closed == ClickResult.Sent)
            {
                for (int verify = 0; verify < 4; verify++)
                {
                    await Task.Delay(200);
                    if (!Current()) return (true, true);
                    if (await captureCurrent() is { } after && InformationControl(after, false) != null)
                    {
                        Step("已返回棋盘", after);
                        if (Current() && BoardRecognizer?.Recognize(ImageBytes.ToBmp(after)) is { } board && Current())
                            ObserveBoard(board);
                        return (true, true);
                    }
                }
                Step("未确认返回棋盘");
            }
            return (true, true);
        }
        Step("未确认信息页打开");
        return (true, false);
    }

    internal static (Point Point, Size Size)? InformationControl(byte[] bytes, bool close)
    {
        using var stream = new MemoryStream(bytes);
        using var frame = new Bitmap(stream);
        double scale = Math.Min(frame.Width / 1434d, frame.Height / 807d);
        int left = (int)((frame.Width - 1434 * scale) / 2);
        int top = (int)((frame.Height - 807 * scale) / 2);
        bool Lit(int x, int y)
        {
            var c = frame.GetPixel(left + (int)(x * scale), top + (int)(y * scale));
            return close ? Math.Min(c.R, Math.Min(c.G, c.B)) > 180 :
                c.G > 115 && c.G - c.R > 35 && c.B - c.R > 30;
        }
        // The cyan lens has a dark center and a diagonal handle. The modal uses a white X.
        int cx = close ? 1348 : 378, cy = close ? 49 : 28;
        Point? best = null;
        int nearest = int.MaxValue;
        for (int y = cy - 12; y <= cy + 12; y++)
        for (int x = cx - (close ? 11 : 22); x <= cx + (close ? 22 : 52); x++)
        {
            int dx = close ? x - cx : Math.Min(Math.Abs(x - cx), Math.Abs(x - 412));
            int distance = dx * dx + (y-cy)*(y-cy);
            if (distance >= nearest) continue;
            bool matches = close
                ? Lit(x,y) && Lit(x-11,y-11) && Lit(x+11,y+11) && Lit(x-11,y+11) && Lit(x+11,y-11) &&
                    !Lit(x,y-12) && !Lit(x+12,y) && !Lit(x-12,y) && !Lit(x,y+12)
                : !Lit(x,y) && Lit(x,y-7) && Lit(x-8,y) && Lit(x+8,y) && Lit(x,y+7) &&
                    Lit(x+6,y+13) && Lit(x-14,y-3);
            if (!matches) continue;
            nearest = distance;
            best = new Point(left + (int)(x*scale), top + (int)(y*scale));
        }
        return best is { } point ? (point, frame.Size) : null;
    }
}
