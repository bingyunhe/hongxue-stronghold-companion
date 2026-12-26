using System.Drawing;
using HongxueCompanion.Core.Interop;
using HongxueCompanion.Core.Services.PassiveCapture;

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
        if (!StartupInformationEnabled || !FrameArbitration().Opening.Needs(FrameEvidence.OpeningLens) || _startupOpportunityConsumed || _startupCancelled ||
            connection is null ||
            RecordStartupInformationAsync is not { } record || EconomyReader is not { } economy) return false;
        var result = await OpenAndRecordInformationAsync(observed, connection, run, capture, economy,
            () => Task.FromResult(_captureScreen()), record, startup: true, onCovered: message => InformationCaptureStatus?.Invoke(message));
        return result.Attempted;
    }

    public async Task<bool> RecordInformationFromSceneAsync(Func<Task<byte[]?>> beginCapture,
        Func<Task<byte[]?>> captureCurrent, Func<Task<bool>> record, Action<string>? onCovered = null)
    {
        WakeFromIdle();
        using var markers = HideBoardMarkers();
        var waiting = System.Diagnostics.Stopwatch.StartNew();
        while (Interlocked.CompareExchange(ref _scanning, 1, 0) != 0)
        {
            if (_disposed || waiting.ElapsedMilliseconds >= 6000) return false;
            await Task.Delay(35);
        }
        try
        {
            lock (_runLock) LogSource("opening", ref _lastOpening, (Arbitration with { ManualOpening = true }).Opening);
            WaitForMarkerBoard();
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
                        onCovered($"放大镜按钮区域被{owner}遮挡，请移开窗口后重新录入。");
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
        finally
        {
            lock (_runLock)
            {
                LogSource("opening", ref _lastOpening, Arbitration.Opening);
                Interlocked.Exchange(ref _scanning, 0);
            }
        }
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
        bool NeedsLens() => (FrameArbitration() with { ManualOpening = !startup }).Opening.Needs(FrameEvidence.OpeningLens);
        if (!Current() || startup && _startupOpportunityConsumed || !NeedsLens()) return (false, false);
        var round = currentHud.Round;
        _startupOpportunityConsumed = true;
        var sample = RecognitionDiagnostics.Samples.Begin(startup ? "中途启动录入" : "对局中手动录入", round);
        void Step(string message, byte[]? image = null)
        {
            RecognitionDiagnostics.Samples.Step(sample, message, image);
            AppLogger.Info("StartupInfo", $"round={round} {message}");
        }
        using var markers = startup ? HideBoardMarkers() : null;
        if (startup) WaitForMarkerBoard();
        if (!NeedsLens()) return (false, false);
        var opened = SendCapturedClick(connection, lens.Point, lens.Size, capture);
        Step($"放大镜 {lens.Point} · {opened}", fresh);
        if (opened == ClickResult.Covered && !connection.IsAdb)
        {
            var owner = CoverAt(connection,lens.Point,lens.Size,capture) ?? "遮挡窗口";
            onCovered?.Invoke($"放大镜按钮被遮挡，请移开{owner}后重新录入。");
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
        return InformationControl(frame, close);
    }

    private static (Point Point, Size Size)? InformationControl(Bitmap frame, bool close)
    {
        double scale = Math.Min(frame.Width / 1434d, frame.Height / 807d);
        int left = (int)((frame.Width - 1434 * scale) / 2);
        int top = (int)((frame.Height - 807 * scale) / 2);
        Point? FindClose(int hudTop)
        {
            bool Lit(int x, int y)
            {
                var c = frame.GetPixel(left + (int)(x * scale), hudTop + (int)(y * scale));
                return Math.Min(c.R, Math.Min(c.G, c.B)) > 180;
            }
            Point? best = null;
            int nearest = int.MaxValue;
            for (int y = 37; y <= 61; y++)
            for (int x = 1337; x <= 1370; x++)
            {
                int distance = (x - 1348) * (x - 1348) + (y - 49) * (y - 49);
                if (distance >= nearest || !Lit(x,y) || !Lit(x-11,y-11) || !Lit(x+11,y+11) ||
                    !Lit(x-11,y+11) || !Lit(x+11,y-11) || Lit(x,y-12) || Lit(x+12,y) ||
                    Lit(x-12,y) || Lit(x,y+12)) continue;
                nearest = distance;
                best = new Point(left + (int)(x * scale), hudTop + (int)(y * scale));
            }
            return best;
        }

        Point? FindLens(int hudTop)
        {
            // Sample just the toolbar beside the round number, in reference-resolution coordinates.
            const int leftEdge = 352, topEdge = 11;
            var light = new byte[88, 44];
            for (int i = 0; i < light.GetLength(0); i++)
            for (int j = 0; j < light.GetLength(1); j++)
            {
                var c = frame.GetPixel(left + (int)((i + leftEdge) * scale), hudTop + (int)((j + topEdge) * scale));
                light[i, j] = (byte)((77 * c.R + 150 * c.G + 29 * c.B) >> 8);
            }

            // Small round and larger oval glyphs have different handle lengths and slopes.
            ReadOnlySpan<(int rx, int ry, int dx, int dy, int hx, int hy, int tipX, int tipY)> shapes =
                [(5, 5, 4, 4, 7, 7, 8, 8), (6, 6, 4, 4, 8, 8, 10, 10), (8, 7, 6, 5, 6, 12, 7, 14)];
            Point? best = null;
            int bestContrast = 35;
            foreach (int anchor in (ReadOnlySpan<int>)[378, 412])
            for (int x = anchor - 8; x <= anchor + 8; x++)
            for (int y = 18; y <= 40; y++)
            {
                int i = x - leftEdge, j = y - topEdge;
                int background = Math.Max(light[i, j], Math.Max(light[i - 18, j], light[i + 19, j]));
                foreach (var s in shapes)
                {
                    int handle = Math.Min(light[i + s.hx, j + s.hy], light[i + s.tipX, j + s.tipY]);
                    if (handle - background <= bestContrast) continue;
                    int cardinal = Math.Min(Math.Min(light[i - s.rx, j], light[i + s.rx, j]),
                        Math.Min(light[i, j - s.ry], light[i, j + s.ry]));
                    int diagonal = Math.Min(Math.Min(light[i - s.dx, j - s.dy], light[i + s.dx, j + s.dy]),
                        Math.Min(light[i - s.dx, j + s.dy], light[i + s.dx, j - s.dy]));
                    int contrast = Math.Min(handle, Math.Min(cardinal, diagonal)) - background;
                    if (contrast <= bestContrast) continue;
                    bestContrast = contrast;
                    best = new Point(left + (int)(x * scale), hudTop + (int)(y * scale));
                }
            }
            return best;
        }

        // Native tall clients anchor the HUD to the top. Letterboxed captures center it.
        var cross = FindClose(top) ?? (top > 0 ? FindClose(0) : null);
        if (close || cross.HasValue) return close && cross is { } point ? (point, frame.Size) : null;
        var lens = FindLens(0) ?? (top > 0 ? FindLens(top) : null);
        return lens is { } center ? (center, frame.Size) : null;
    }
}
