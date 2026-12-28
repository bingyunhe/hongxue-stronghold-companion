using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using HongxueCompanion.Core.Data;

namespace HongxueCompanion.Core.Services;

// Panel layout and bright-name recognition follow StrongholdAssistant; see NOTICE.
public sealed class RoundEnemyReader(IOcrEngine ocr, GarrisonRoundRouteStore? routes = null, IReadOnlySet<string>? bountyNames = null)
{
    internal bool IsBossRound(string? mode, int round) => routes?.PlacementWaveRound(mode, round) >= 14;

    internal readonly record struct Layout(Rectangle Title, Rectangle Names, Point? Button,
        bool HasBountyHeading, bool Scrolled, bool MoreBelow)
    {
        internal bool BottomUnknown { get; init; }
        internal bool HasLeaderHeading { get; init; }
        internal bool FullHeightWithoutThumb { get; init; }
        // A newly opened panel starts at the top. Height only affects proof of the bottom.
        internal bool StartsAtTop => !Scrolled;
        internal bool EndsAtBottom => !MoreBelow && !BottomUnknown && !FullHeightWithoutThumb;
        internal bool WideScrollablePanel { get; init; }
        internal int ThumbTop { get; init; }
        internal int ThumbBottom { get; init; }
    }

    private static Rectangle Area(Size size, int x, int y, int w, int h)
    {
        double scale = Math.Min(size.Width / 1920d, size.Height / 1080d);
        int origin = (size.Width - (int)(1920 * scale)) / 2;
        return new(origin + (int)(x * scale), (int)(y * scale), (int)(w * scale), (int)(h * scale));
    }

    private static List<(int Top, int Bottom, int Origin, bool Clipped)> FindPortraits(
        Bitmap frame, Layout layout, double scale)
    {
        // The two narrow raised sides of a portrait persist for its full height.
        var left = Area(frame.Size, layout.WideScrollablePanel ? 1140 : 1120, 0, 27, 1);
        var right = Area(frame.Size, layout.WideScrollablePanel ? 1261 : 1228, 0, 27, 1);
        int shoulder = Math.Max(2, (int)Math.Round(6 * scale));
        bool HasRim(Rectangle strip, int y)
        {
            for (int x = strip.Left; x < strip.Right; x++)
            {
                int peak = frame.GetPixel(x, y).G;
                if (peak - frame.GetPixel(x - shoulder, y).G >= 26 &&
                    peak - frame.GetPixel(x + shoulder, y).G >= 26) return true;
            }
            return false;
        }

        int start = layout.Title.Top, end = layout.Names.Bottom;
        int width = right.Left - left.Left;
        int top = -1, last = -1;
        var rows = new List<(int, int, int, bool)>();
        for (int y = start; y <= end; y++)
        {
            if (y < end && HasRim(left, y) && HasRim(right, y))
            {
                if (top < 0) top = y;
                last = y;
                continue;
            }
            if (top < 0 || y < end && y - last <= 5 * scale) continue;
            int height = last - top + 1;
            bool nearTop = layout.Scrolled && top - start <= 20 * scale;
            bool nearBottom = top + width >= end - 8 * scale && end - last < width / 2;
            bool clipped = height < width * .88 || nearTop && top - start <= 8 * scale && height < width;
            if (height <= width * 1.25 && (height >= width * .88 ||
                height >= 7 * scale && (nearTop || nearBottom)))
                rows.Add((top, last, clipped && nearTop ? last - width + 1 : top, clipped));
            top = -1;
        }
        return rows;
    }

    internal static Rectangle ProbeArea(Size size) => Area(size, 1110, 100, 260, 155);

    internal static bool ProbeVisible(Bitmap strip, Size size)
    {
        var heading = InspectHeading(strip, size, ProbeArea(size).Location);
        return heading.Dark && heading.Visible;
    }

    private static (bool Visible, bool Bounty, bool Leader, bool Dark, Rectangle Edge) InspectHeading(Bitmap frame, Size size, Point offset)
    {
        double scale = Math.Min(size.Width / 1920d, size.Height / 1080d);
        var title = Area(size, 1170, 105, 99, 55);
        var edge = Area(size, 1125, 165, 5, 84);
        var header = Area(size, 1268, 103, 100, 59);
        var gutter = Area(size, 1265, 164, 30, 84);
        title.Offset(-offset.X, -offset.Y);
        edge.Offset(-offset.X, -offset.Y);
        header.Offset(-offset.X, -offset.Y);
        gutter.Offset(-offset.X, -offset.Y);
        int white = 0, gold = 0, red = 0, darkTitle = 0;
        for (int y = title.Top; y < title.Bottom; y += 2)
        for (int x = title.Left; x < title.Right; x += 2)
        {
            var color = frame.GetPixel(x, y);
            if (color.R >= 172 && color.G >= 172 && color.B >= 172) white++;
            if (Gold(color)) gold++;
            if (color.R > 115 && color.R > color.G * 1.8 && color.R > color.B * 1.8) red++;
            if (color.R + color.G + color.B < 180) darkTitle++;
        }
        bool HasDarkBackground(Rectangle strip, int ceiling, double share)
        {
            int dark = 0;
            for (int y = strip.Top; y < strip.Bottom; y += 2)
            for (int x = strip.Left; x < strip.Right; x += 2)
            {
                var p = frame.GetPixel(x, y);
                if (p.R + p.G + p.B < ceiling) dark++;
            }
            return dark >= (strip.Width + 1) / 2 * ((strip.Height + 1) / 2) * share;
        }
        int titleSamples = ((title.Width + 1) / 2) * ((title.Height + 1) / 2);
        var titleThreshold = titleSamples * .012;
        bool headingVisible = white >= titleThreshold;
        bool bounty = gold >= titleThreshold;
        bool darkEdge = HasDarkBackground(edge, 138, .68);
        if (!darkEdge)
        {
            // Desktop captures can place the first portrait over the usual edge sample.
            edge.Offset(-(int)(12 * scale), 0);
            darkEdge = HasDarkBackground(edge, 138, .68);
        }
        // Covenant icons can supply bright pixels over a dark edge on the board.
        // The panel also has a dark header and a gutter between portraits and names.
        var narrowGutter = Area(size, 1246, 164, 11, 84);
        narrowGutter.Offset(-offset.X, -offset.Y);
        bool panelBackground = darkEdge && darkTitle >= titleSamples * .24 &&
            HasDarkBackground(header, 180, .55) && (HasDarkBackground(gutter, 165, .65) ||
                HasDarkBackground(gutter, 165, .20) && HasDarkBackground(narrowGutter, 165, .85));
        if (panelBackground)
        {
            // The shaded header (or the empty gaps between scrolled names) has
            // flat horizontal bands. Dark palace scenery behind icons does not.
            int flatRows = 0;
            for (int y = header.Top; y < header.Bottom && flatRows < 3; y += 2)
            {
                int min = 255, max = 0;
                for (int n = 0; n <= 8; n++)
                {
                    int value = frame.GetPixel(header.Left + n * (header.Width - 1) / 8, y).G;
                    min = Math.Min(min, value);
                    max = Math.Max(max, value);
                }
                if (max <= 76 && max - min <= 16) flatRows++;
            }
            panelBackground = flatRows >= 3;
        }
        bool leader = red >= titleThreshold && red > gold;
        return (headingVisible || bounty || leader, bounty, leader, panelBackground, edge);
    }

    internal static Rectangle EnemyButtonArea(Size size) => Area(size, 1300, 24, 185, 42);

    internal static Layout Inspect(Bitmap frame, bool locateButton)
    {
        double scale = Math.Min(frame.Width / 1920d, frame.Height / 1080d);
        var (headingVisible, bounty, leader, darkEdge, edge) = InspectHeading(frame, frame.Size, Point.Empty);
        var title = Area(frame.Size, 1154, 94, 124, 66);
        var names = Area(frame.Size, 1250, 163, 416, 690);
        int searchBottom = names.Bottom;
        var (thumbTop, thumbBottom) = (0, 0);
        int topInset = 14;
        bool wideScrollablePanel = false;
        bool compactPanel = false;
        // A scrolled portrait may fill the title probe. Require both a wide scrollbar
        // below its initial position and the continuous top rim across the panel.
        var wideSpan = Area(frame.Size, 1125, 0, 637, 1);
        if (!darkEdge)
        {
            for (int y = title.Top; y <= title.Top + 8 * scale; y++)
            {
                if (!HasPanelRim(wideSpan, y)) continue;
                var track = Area(frame.Size, 1748, 96, 13, 755);
                var thumb = FindScrollThumb(frame, track, scale);
                if (thumb.Top <= title.Top + 25 * scale) break;
                (thumbTop, thumbBottom) = thumb;
                topInset = 25;
                darkEdge = wideScrollablePanel = true;
                leader = bounty = false;
                break;
            }
        }
        if (darkEdge)
        {
            // Find the bottom along the inner left edge, away from the portraits and text.
            int edgeColumn = edge.Left + edge.Width / 2, outside = 0;
            for (int y = edge.Bottom; y < names.Bottom; y += 2)
            {
                var p = frame.GetPixel(edgeColumn, y);
                outside = p.R + p.G + p.B > 195 ? outside + 1 : 0;
                if (outside != 4) continue;
                int bottom = y - 6;
                // A full-height list can also fit without a thumb. Verify a continuous
                // bottom edge across the name column before treating it as a single page.
                int border = 0;
                for (int n = 0; n < 9; n++)
                {
                    int x = names.Left + n * names.Width / 9;
                    int above = frame.GetPixel(x, bottom - 5).G;
                    int below = frame.GetPixel(x, bottom + 3).G;
                    if (below - above >= 28) border++;
                }
                if (bottom < 570 * scale && border < 8) continue;
                names.Height = bottom - names.Top;
                compactPanel = border >= 8;
                break;
            }
            var scrollbar = wideScrollablePanel ? Area(frame.Size, 1748, 96, 13, 755) : Area(frame.Size, 1668, 96, 22, 755);
            scrollbar.Height = searchBottom - scrollbar.Top;
            if (!wideScrollablePanel) (thumbTop, thumbBottom) = FindScrollThumb(frame, scrollbar, scale);
            if (thumbBottom == 0)
            {
                topInset = 25;
                scrollbar = Area(frame.Size, 1748, 96, 13, 755);
                scrollbar.Height = searchBottom - scrollbar.Top;
                (thumbTop, thumbBottom) = FindScrollThumb(frame, scrollbar, scale);
                wideScrollablePanel = thumbBottom > 0;
            }
            if (thumbBottom == 0 && !compactPanel)
            {
                // A short panel has a thin raised border extending across both outer gutters.
                // A section header stops inside those gutters.
                // Sample just inside the vertical frame: on the palace theme
                // x=1110 can already be on the tile outside the panel.
                var span = Area(frame.Size, 1125, 0, 540, 1);
                for (int y = edge.Bottom; y < names.Bottom; y++)
                {
                    if (!HasPanelRim(span, y)) continue;
                    names.Height = y - names.Top;
                    compactPanel = true;
                    break;
                }
            }
            if (thumbBottom > 0)
            {
                // A thin horizontal border survives even over a dark battlefield, where the left edge
                // alone can continue well below the panel. Verify it across the text column.
                bool borderFound = false;
                for (int y = thumbBottom + 1; y < searchBottom; y++)
                {
                    int min = 255, max = 0;
                    for (int n = 0; n < 9; n++)
                    {
                        int value = frame.GetPixel(names.Left + n * names.Width / 9, y).G;
                        min = Math.Min(min, value);
                        max = Math.Max(max, value);
                    }
                    bool brightBorder = min >= 67 && max - min <= 24;
                    // At the foot of the track the border can be dim over palace tiles.
                    // Check that it extends to the panel gutter and stands above the row behind it.
                    // On the wider panel a dark bottom rim extends through both the
                    // portrait and name columns, with the battlefield directly below it.
                    if (!brightBorder && wideScrollablePanel && min >= 32 && max - min <= 3)
                    {
                        int differentBelow = 0;
                        int belowMin = 255, belowMax = 0;
                        for (int n = 0; n <= 12; n++)
                        {
                            int x = title.Left + n * (scrollbar.Left - title.Left) / 12;
                            int rim = frame.GetPixel(x, y).G;
                            if (Math.Abs(rim - min) > 3) break;
                            int below = frame.GetPixel(x, y + 2).G;
                            belowMin = Math.Min(belowMin, below);
                            belowMax = Math.Max(belowMax, below);
                            if (Math.Abs(below - rim) >= 8) differentBelow++;
                            if (n == 12 && differentBelow >= 6 && belowMax - belowMin > 30)
                            {
                                names.Height = y - names.Top;
                                borderFound = true;
                            }
                        }
                        if (borderFound) break;
                    }
                    if (!brightBorder)
                    {
                        if (y - thumbBottom > 20 * scale || min < 32 || max - min > 12 ||
                            Math.Abs(frame.GetPixel(edgeColumn, y).G - min) > 12) continue;
                        int raised = 0;
                        for (int n = 0; n < 9; n++)
                            if (frame.GetPixel(names.Left + n * names.Width / 9, y - 2).G <= min - 20) raised++;
                        if (raised < 8) continue;
                    }
                    // A section heading can span the portrait and names but stops before the
                    // scrollbar gutter. Require the rim itself to reach that gutter, even when dim.
                    int gutter = scrollbar.Left - 2;
                    if (frame.GetPixel(gutter, y).G < min - 12 || frame.GetPixel(gutter, y - 2).G > min - 15) continue;
                    names.Height = y - names.Top;
                    borderFound = true;
                    break;
                }
                // Beyond the apparent panel edge, grey scenery can resemble a scrollbar.
                if (!borderFound && thumbBottom > names.Bottom)
                {
                    scrollbar.Height = Math.Max(0, names.Bottom - scrollbar.Top);
                    (thumbTop, thumbBottom) = FindScrollThumb(frame, scrollbar, scale);
                }
            }
        }

        bool HasPanelRim(Rectangle span, int y)
        {
            int raised = 0;
            Span<int> levels = stackalloc int[11];
            for (int n = 0; n <= 10; n++)
            {
                int x = span.Left + n * span.Width / 10;
                levels[n] = frame.GetPixel(x, y).G;
                int contrast = levels[n] - frame.GetPixel(x, y - Math.Max(2, (int)(3 * scale))).G;
                if (contrast >= 16) raised++;
                else if (n is 0 or 10) return false;
            }
            // Require both gutters, but tolerate local changes behind a translucent rim.
            levels.Sort();
            return raised >= 9 && levels[9] - levels[1] <= 24;
        }

        bool fullHeightWithoutThumb = thumbBottom == 0 && names.Bottom >= 570 * scale;
        // In the standard layout the scrollable viewport ends at y=642 (1080p).
        // For taller lists, require the actual rim across both outer gutters and
        // clearance above that limit. A missing thumb on a full page proves nothing.
        // The wide viewport ends at y=475 on a 720p frame (about 713 at 1080p).
        // Its bottom rim reaches the wide scrollbar gutter even on a single page.
        if (fullHeightWithoutThumb && darkEdge && names.Bottom < (713 - 8) * scale)
        {
            var outerGutters = Area(frame.Size, 1108, 0, 572, 1);
            int tolerance = Math.Max(1, (int)Math.Ceiling(2 * scale));
            for (int y = names.Bottom - tolerance; y <= names.Bottom + tolerance; y++)
            {
                bool standard = compactPanel && names.Bottom < (642 - 8) * scale && HasPanelRim(outerGutters, y);
                if (!standard)
                {
                    if (!HasPanelRim(wideSpan, y)) continue;
                    // The unoccupied part of a scroll track is much dimmer than
                    // its thumb, but still forms a stripe against the inner gutter.
                    var track = Area(frame.Size, 1754, 0, 8, 1);
                    int stripedRows = 0;
                    for (int n = 1; n <= 12; n++)
                    {
                        int row = title.Bottom + n * (y - title.Bottom) / 13;
                        int gutter = frame.GetPixel(track.Left - (int)(8 * scale), row).G;
                        for (int x = track.Left; x < track.Right; x++)
                        {
                            if (Math.Abs(frame.GetPixel(x, row).G - gutter) <= 12) continue;
                            stripedRows++;
                            break;
                        }
                    }
                    if (stripedRows >= 3) continue;
                    names.Height = y - names.Top;
                    compactPanel = true;
                }
                fullHeightWithoutThumb = false;
                break;
            }
        }

        if (compactPanel && thumbBottom == 0 && HasPanelRim(wideSpan, names.Bottom))
            wideScrollablePanel = true;
        var button = locateButton ? FindEnemyButton(frame, EnemyButtonArea(frame.Size), scale) : null;
        bool panel = darkEdge && (headingVisible || thumbBottom > 0);
        return new(panel ? title : Rectangle.Empty, names, button, bounty,
            thumbTop > title.Top + topInset * scale, thumbBottom > 0 && thumbBottom < names.Bottom - 20 * scale)
        {
            BottomUnknown = thumbBottom == 0 && !compactPanel,
            HasLeaderHeading = leader,
            FullHeightWithoutThumb = fullHeightWithoutThumb,
            WideScrollablePanel = wideScrollablePanel, ThumbTop = thumbTop, ThumbBottom = thumbBottom
        };
    }

    private static Point? FindEnemyButton(Bitmap frame, Rectangle strip, double scale)
    {
        var gold = new byte[strip.Width * strip.Height];
        for (int y = 0; y < strip.Height; y++)
        for (int x = 0; x < strip.Width; x++)
        {
            var pixel = frame.GetPixel(strip.X + x, strip.Y + y);
            if (pixel.G >= .62 * pixel.R && pixel.G <= pixel.R + 5 && pixel.B < .75 * pixel.G)
                gold[y * strip.Width + x] = pixel.R;
        }

        // The glowing border can span 90 pixels. Match the three glyphs inside it.
        foreach (byte brightness in (ReadOnlySpan<byte>)[165, 138])
        {
            var components = FindGoldComponents(gold, strip.Size, brightness, (int)Math.Ceiling(15 * scale * scale));
            foreach (var lens in components)
            {
                if (!Between(lens.Width, 15, 30) || !Between(lens.Height, 15, 37)) continue;
                foreach (var first in components)
                {
                    int y = first.Top + first.Height / 2;
                    if (!IsArrow(first) || !Between(first.Left - lens.Left, 22, 39)
                        || !Between(y - (lens.Top + lens.Height / 2), -5, 10)) continue;
                    foreach (var second in components)
                    {
                        if (IsArrow(second) && Between(second.Left - first.Left, 11, 20)
                            && Math.Abs(second.Top - first.Top) <= 3 * scale
                            && Math.Abs(second.Width - first.Width) <= 4 * scale
                            && Math.Abs(second.Height - first.Height) <= 4 * scale)
                            return new Point(strip.X + (lens.Left + second.Right) / 2, strip.Y + y);
                    }
                }
            }
        }
        return null;

        bool IsArrow(Rectangle component) => Between(component.Width, 6, 16) && Between(component.Height, 7, 17);
        bool Between(int pixels, int min, int max) => pixels >= Math.Floor(min * scale) && pixels <= Math.Ceiling(max * scale);
    }

    private static List<Rectangle> FindGoldComponents(byte[] gold, Size size, byte brightness, int minPixels)
    {
        var components = new List<Rectangle>();
        var visited = new bool[gold.Length];
        var pending = new Queue<Point>();
        for (int y = 0; y < size.Height; y++)
        for (int x = 0; x < size.Width; x++)
        {
            if (!Visit(x, y)) continue;
            int left = x, top = y, right = x, bottom = y, count = 0;
            while (pending.TryDequeue(out var p))
            {
                left = Math.Min(left, p.X);
                right = Math.Max(right, p.X);
                top = Math.Min(top, p.Y);
                bottom = Math.Max(bottom, p.Y);
                count++;
                Visit(p.X - 1, p.Y);
                Visit(p.X + 1, p.Y);
                Visit(p.X, p.Y - 1);
                Visit(p.X, p.Y + 1);
            }
            if (count >= minPixels) components.Add(Rectangle.FromLTRB(left, top, right + 1, bottom + 1));
        }
        return components;

        bool Visit(int x, int y)
        {
            if ((uint)x >= (uint)size.Width || (uint)y >= (uint)size.Height) return false;
            int index = y * size.Width + x;
            if (visited[index] || gold[index] < brightness) return false;
            visited[index] = true;
            pending.Enqueue(new Point(x, y));
            return true;
        }
    }

    private static (int Top, int Bottom) FindScrollThumb(Bitmap frame, Rectangle strip, double scale)
    {
        (int Top, int Bottom) longest = default;
        int shoulder = Math.Max(2, (int)(7 * scale));
        for (int x = strip.Left; x < strip.Right; x++)
        {
            int start = strip.Top;
            for (int y = strip.Top; y < strip.Bottom; y++)
            {
                var p = frame.GetPixel(x, y);
                // A tinted thumb is a stripe, unlike the single-pixel outer frame.
                if (p.R is >= 106 and <= 142 && Math.Abs(p.R - p.G) <= 4 && Math.Abs(p.R - p.B) <= 4 ||
                    p.G - frame.GetPixel(x - shoulder, y).G > 50 &&
                    p.G - frame.GetPixel(x + shoulder, y).G > 50 &&
                    Math.Abs(p.G - frame.GetPixel(x + 1, y).G) <= 16)
                {
                    if (y - start > longest.Bottom - longest.Top) longest = (start, y);
                }
                else start = y + 1;
            }
        }
        return longest.Bottom - longest.Top >= 35 * scale ? longest : default;
    }

    internal async Task<RoundEnemyReadResult?> ReadAsync(byte[] screenshot, Bitmap frame, Layout layout,
        RoundEnemyReadResult? previousPage = null, string? mode = null, int round = 0, Func<bool>? stillRequested = null)
    {
        if (layout.Title.IsEmpty || stillRequested?.Invoke() == false) return null;
        var title = layout.Title;
        title.Height = layout.Names.Bottom - title.Top;
        var headings = await ocr.RecognizeRegionAsync(screenshot, title.X, title.Y, title.Width, title.Height);
        if (stillRequested?.Invoke() == false) return null;
        var sections = headings.Select(t => (Name: Heading(t.Text), t.Box))
            .Where(t => t.Name is "敌人" or "悬赏" or "领袖").OrderBy(t => t.Box.Y).ToArray();
        string? inherited = layout.Scrolled ? previousPage?.LastSection : null;
        // A small scroll can hide the gold title but leave its rows above the enemy heading.
        bool bountyPrefix = bountyNames is not null && (sections.FirstOrDefault().Name == "敌人" ||
            sections.Length == 0 && layout.HasBountyHeading);
        bool continuation = inherited is not null || bountyPrefix || layout.HasLeaderHeading;
        double scrollTop = layout.ThumbTop / (double)frame.Height, scrollBottom = layout.ThumbBottom / (double)frame.Height;
        bool leaderContinuation = layout.Scrolled && inherited == "领袖" &&
            RoundEnemyReadResult.OverlapsLeader(previousPage, scrollTop, scrollBottom);
        double scale = Math.Min(frame.Width / 1920d, frame.Height / 1080d);
        var portraits = FindPortraits(frame, layout, scale);
        if (sections.Length == 0 && portraits.Count == 0 && leaderContinuation)
            return new([], [], false, false, false, "领袖", 0)
                { ScrollTop = scrollTop, ScrollBottom = scrollBottom, LeaderContinuation = true };
        if (sections.Length == 0 && portraits.Count == 0 && !continuation) return null;

        var area = layout.Names;
        // A heading box can include the count or portrait to its left. It may move
        // the name column right for a larger UI, but must not pull it into portraits.
        int textLeft = sections.Length > 0 ? Math.Max(area.X, sections[0].Box.X + (int)(74 * scale)) : area.X;
        area.Width = area.Right - textLeft;
        area.X = textLeft;
        if (layout.Scrolled)
        {
            var bottom = area.Bottom;
            area.Y = title.Top;
            area.Height = bottom - area.Top;
        }
        using var names = frame.Clone(area, PixelFormat.Format24bppRgb);
        var bands = new List<(int Top, int Bottom)>();
        int firstColumns = (int)(160 * scale);
        var data = names.LockBits(new Rectangle(Point.Empty, names.Size), ImageLockMode.ReadWrite, PixelFormat.Format24bppRgb);
        try
        {
            var row = new byte[names.Width * 3];
            for (int y = 0; y < names.Height; y++)
            {
                var address = IntPtr.Add(data.Scan0, y * data.Stride);
                Marshal.Copy(address, row, 0, row.Length);
                int count = 0;
                for (int i = 0; i < row.Length; i += 3)
                {
                    bool bright = row[i] >= 190 && row[i + 1] >= 190 && row[i + 2] >= 190;
                    if (bright && i < firstColumns * 3) count++;
                    row[i] = row[i + 1] = row[i + 2] = bright ? (byte)255 : (byte)0;
                }
                Marshal.Copy(row, 0, address, row.Length);
                if (count < 11 * scale) continue;
                if (bands.Count == 0 || y - bands[^1].Bottom > 6 * scale) bands.Add((y, y));
                else bands[^1] = (bands[^1].Top, y);
            }
        }
        finally { names.UnlockBits(data); }
        bool clippedTail = bands.Count > 0 && bands[^1].Bottom >= names.Height - 2 && bands[^1].Bottom - bands[^1].Top < 12 * scale;
        bands.RemoveAll(b => b.Bottom - b.Top < 12 * scale);
        if (bands.Count == 0 && portraits.Count == 0) return new([], [], layout.StartsAtTop,
            layout.EndsAtBottom, true, null, 0);

        if (stillRequested?.Invoke() == false) return null;
        var candidates = routes?.PossibleEnemies(mode, round);
        // Leader descriptions and the fade at the bottom of the panel lose strokes in the white mask.
        // Read the original name column once; the mask still distinguishes titles from description lines.
        var mixedLeaderPage = sections.Any(s => s.Name == "领袖") && sections.Any(s => s.Name == "敌人") && candidates is { Count: > 0 };
        var words = mixedLeaderPage
            ? (await ocr.RecognizeRegionAsync(screenshot, area.X, area.Y, area.Width, area.Height))
                .Select(w => new OcrTextResult(w.Text, (w.Box.X - area.X, w.Box.Y - area.Y, w.Box.W, w.Box.H))).ToArray()
            : await ocr.RecognizeRegionAsync(ImageBytes.Encode(names), 0, 0, names.Width, names.Height);
        if (mixedLeaderPage)
        {
            var enemyHeading = sections.First(s => s.Name == "敌人").Box;
            foreach (var word in words.Where(w => candidates!.Contains(Normalize(w.Text)) &&
                w.Box.Y + area.Y >= enemyHeading.Y + enemyHeading.H && w.Box.H >= 14 * scale))
            {
                int middle = word.Box.Y + word.Box.H / 2;
                if (!bands.Any(b => middle >= b.Top && middle <= b.Bottom))
                    bands.Add((word.Box.Y, Math.Min(names.Height - 1, word.Box.Y + word.Box.H - 1)));
            }
            bands.Sort();
        }
        // Associate one name band with each portrait before interpreting OCR text.
        // A missing band still occupies a roster slot.
        var slots = new List<(int Top, int Bottom, int Origin, bool Clipped)>();
        if (portraits.Count > 0)
        {
            foreach (var portrait in portraits)
            {
                int origin = portrait.Origin - area.Top;
                var band = bands.FirstOrDefault(b => b.Top >= origin - 10 * scale &&
                    b.Top <= origin + 32 * scale, (Top: -1, Bottom: -1));
                slots.Add((band.Top, band.Bottom, portrait.Origin, portrait.Clipped));
            }
        }
        else
        {
            foreach (var b in bands) slots.Add((b.Top, b.Bottom, area.Top + b.Top, false));
        }
        var rows = new List<RoundEnemyRow>();
        var enemies = new List<string>();
        var leaders = new List<string>();
        var bounties = new List<string>();
        bool unread = false, validAfterUnread = false, readEnemySection = false;
        int retries = 0, section = -1;
        foreach (var (top, bottom, origin, clipped) in slots)
        {
            if (stillRequested?.Invoke() == false) return null;
            while (section + 1 < sections.Length && sections[section + 1].Box.Y + sections[section + 1].Box.H / 2 < (top < 0 ? origin : area.Top + top))
                section++;
            // The leading portion of an overlapping scrolled page can be
            // the preceding leader's description, with no name or heading.
            if (section < 0 && leaderContinuation && portraits.Count == 0) continue;
            if (section < 0 && !continuation)
            {
                unread = true;
                rows.Add(new(null, null, origin / (double)frame.Height, clipped));
                continue;
            }
            var band = words.Where(t => t.Box.Y + t.Box.H / 2 >= top && t.Box.Y + t.Box.H / 2 <= bottom)
                .OrderBy(t => t.Box.X).ToArray();
            var name = band.Length > 0 && band.All(t => t.Box.H >= 14 * scale && t.Box.H <= 42 * scale)
                ? string.Concat(band.Select(t => t.Text.Trim())) : "";
            name = Normalize(name);
            if (section < 0 && previousPage is not null)
            {
                // A partly repeated page can start in the preceding bounty or leader block.
                if (previousPage.Leaders.Contains(name)) inherited = "领袖";
                else if (previousPage.Bounties.Contains(name) && !previousPage.Names.Contains(name)) inherited = "悬赏";
                else if (previousPage.Names.Contains(name)) inherited = "敌人";
            }
            var kind = section >= 0 ? sections[section].Name
                : inherited == "敌人" && sections.Length == 0 ? inherited
                : layout.HasLeaderHeading ? "领袖"
                : bountyPrefix && inherited != "领袖" ? "悬赏" : inherited;
            bool RegularEnemy(string value) => candidates!.Contains(value) ||
                // This named summon appears as its own panel entry in 管's battle, outside the spawn table.
                value == "“余音”" && candidates.Contains("假想敌：管");
            bool CarryoverBounty(string value) => kind == "敌人" && candidates is { Count: > 0 } &&
                !RegularEnemy(value) && previousPage?.Leaders.Contains(value) != true && bountyNames?.Contains(value) == true;
            bool Known(string value) => kind switch
            {
                "悬赏" when bountyNames is not null => bountyNames.Contains(value),
                "敌人" when candidates is { Count: > 0 } => RegularEnemy(value) || CarryoverBounty(value),
                _ => true
            };
            string PanelName(string value)
            {
                if (kind != "敌人" || candidates is null || candidates.Contains(value)) return value;
                var quoted = "“" + value.Trim('“', '”', '"') + "”";
                return candidates.Contains(quoted) ? quoted : value;
            }
            name = PanelName(name);
            if (top >= 0 && (name.Length == 0 || !Known(name)))
            {
                retries++;
                name = PanelName(Normalize(await ReadNameLineAsync(frame, area, names, top, bottom, scale)));
                if (!Known(name) && kind is "敌人" or "悬赏")
                    name = CorrectSingleCharacter(name, candidates, bountyNames, kind == "悬赏") ?? name;
            }
            bool recognized = name.Length > 0 && Known(name);
            // A name cut by the upper rim can sit under the W prompt. Only restore
            // an already read row when the thumb travel identifies its portrait.
            if (!recognized && clipped && rows.Count == 0 && section < 0 && layout.Scrolled &&
                previousPage?.PreviousPortrait(origin / (double)frame.Height, scrollTop, scrollBottom) is
                    { Name: { } priorName, Kind: { } priorKind, Clipped: false })
            {
                name = priorName;
                kind = priorKind;
                recognized = true;
            }
            var rowKind = CarryoverBounty(name) ? "悬赏" : kind;
            rows.Add(new(rowKind, recognized ? name : null, origin / (double)frame.Height, clipped)
                { HasHeading = section >= 0 });
            if (!recognized) { unread = true; continue; }
            validAfterUnread |= unread;
            readEnemySection |= kind == "敌人";
            (rowKind == "悬赏" ? bounties : rowKind == "领袖" ? leaders : enemies).Add(name);
        }
        return new(enemies.ToArray(), bounties.ToArray(),
            layout.StartsAtTop,
            layout.EndsAtBottom,
            unread || clippedTail || sections.Any(s => s.Name == "敌人") && !readEnemySection,
            sections.Length > 0 ? sections[^1].Name : rows.LastOrDefault()?.Kind ?? inherited, retries)
        { BountyLanes = LocateBountyLanes(frame, bounties), Leaders = leaders.ToArray(),
            Rows = rows.ToArray(), HasPortraits = portraits.Count > 0, ViewHeight = (area.Bottom - title.Top) / (double)frame.Height,
            ScrollTop = scrollTop, ScrollBottom = scrollBottom, LeaderContinuation = leaderContinuation,
            UnreadTailAnchor = (unread && !validAfterUnread || clippedTail && !unread) && enemies.Count > 0
                ? enemies[^1] : null };
    }

    internal string? FindMergedBounty(string? mode, int round, string[] names)
    {
        if (routes is null || bountyNames is null || names.Length < 2 || !names.Any(bountyNames.Contains)) return null;
        var remaining = names.ToHashSet(StringComparer.Ordinal);
        if (remaining.Count != names.Length) return null;
        string? match = null;
        foreach (var name in names)
        {
            if (!bountyNames.Contains(name)) continue;
            remaining.Remove(name);
            // Every compatible group must equal the remainder. If any group could
            // contain the original list, it would be larger and fail this check.
            bool exact = routes.ConfirmsOrdinaryRoster(mode, round, remaining);
            remaining.Add(name);
            if (!exact) continue;
            if (match != null) return null;
            match = name;
        }
        return match;
    }

    // Work in the same centered game viewport as the panel reader. Only the enemy staging
    // area is searched: the handbook portrait to its right depicts the same unit.
    internal static Dictionary<string, string> LocateBountyLanes(Bitmap frame, IReadOnlyList<string> bounties)
    {
        var result = new Dictionary<string, string>();
        if (!bounties.Contains("遮天面包机")) return result;
        using var board = new Bitmap(358, 202);
        using (var g = Graphics.FromImage(board))
            g.DrawImage(frame, new Rectangle(0, 0, 358, 202), Area(frame.Size, 0, 0, 1920, 1080), GraphicsUnit.Pixel);
        Point Gate(Rectangle area)
        {
            int count = 0, sx = 0, sy = 0;
            for (int y = area.Top; y < area.Bottom; y++)
            for (int x = area.Left; x < area.Right; x++)
            {
                var c = board.GetPixel(x, y);
                if (c.R < 152 || c.R < c.G * 1.8 || c.R < c.B * 1.8) continue;
                count++; sx += x; sy += y;
            }
            return count < 45 ? Point.Empty : new Point(sx / count, sy / count);
        }
        var upper = Gate(new Rectangle(55, 37, 45, 42));
        var lower = Gate(new Rectangle(28, 117, 56, 48));
        if (upper.IsEmpty || lower.IsEmpty) return result;
        // The saucer has a pale central dome with a turquoise rim above and on both sides.
        bool Rim(Color c) => c.G - c.R > 24 && Math.Abs(c.G - c.B) < 14 && c.G >= 120;
        string? found = null;
        for (int y = 48; y < 193; y++)
        for (int x = 42; x < 202; x++)
        {
            var center = board.GetPixel(x, y);
            if (Math.Min(center.R, Math.Min(center.G, center.B)) < 219 ||
                !Rim(board.GetPixel(x - 7, y)) || !Rim(board.GetPixel(x + 7, y - 2)) ||
                !Rim(board.GetPixel(x - 3, y - 6))) continue;
            double Distance(Point gate) => Math.Sqrt(Math.Pow(x - gate.X, 2) + Math.Pow(y - gate.Y, 2));
            double diff = Distance(upper) - Distance(lower);
            if (Math.Abs(diff) < 12) return result;
            var lane = diff > 0 ? "lower" : "upper";
            if (found != null && found != lane) return result;
            found = lane;
        }
        if (found != null) result["遮天面包机"] = found;
        return result;
    }

    private static string Heading(string text)
    {
        var label = text.Replace(" ", "").Trim();
        // OCR can join the section icon and its label into one three-character token.
        return label.Length == 3 && label[1..] is "敌人" or "悬赏" or "领袖" ? label[1..] : label;
    }

    private static string Normalize(string text)
    {
        text = text.Trim().Replace(" ", "").Replace('•', '·');
        if (text.StartsWith("假想敌:", StringComparison.Ordinal)) text = text.Replace(":", "：");
        // The white mask can turn 裔 into 商 and the OCR model can return 茲.
        if (text.Length > 5 && text[4] is '裔' or '商' &&
            (text.StartsWith("萨卡茲子", StringComparison.Ordinal) || text.StartsWith("萨卡兹子", StringComparison.Ordinal)))
            return "萨卡兹子裔" + text[5..];
        return text switch
        {
            "磨茗" => "磨砻",
            "残党乐团圓号手" => "残党乐团圆号手",
            "Dor-a号失败品" => "Dor-α号失败品",
            "异质裂兽·a" => "异质裂兽·α",
            "余音" or "“余音" or "余音”" => "“余音”",
            "假想敌：胃" or "假想敌：岗" or "假想敌：冑" => "假想敌：胄",
            _ => text
        };
    }

    private static readonly char[] NameQuotes = ['“', '”', '‘', '’', '「', '」', '『', '』', '"', '\''];

    internal static string? CorrectSingleCharacter(string name, IReadOnlySet<string>? candidates,
        IReadOnlySet<string>? bountyNames, bool bountySection)
    {
        var text = name.Trim(NameQuotes);
        if (text.Length < 4 || !bountySection && candidates is not { Count: > 0 }) return null;
        string? match = null;
        int index = -1;
        if (!FindUnique(bountySection ? bountyNames : candidates)) return null;
        if (!bountySection && match is null && !FindUnique(bountyNames)) return null;
        if (match is null || !char.IsLetterOrDigit(text[index]) || !char.IsLetterOrDigit(match.Trim(NameQuotes)[index]))
            return null;
        return Conflicts(candidates) || Conflicts(bountyNames) ? null : match;

        bool FindUnique(IReadOnlySet<string>? pool)
        {
            if (pool is null) return true;
            foreach (var candidate in pool)
            {
                int difference = SingleDifference(text, candidate.Trim(NameQuotes));
                if (difference < 0) continue;
                if (match is not null) return false;
                match = candidate;
                index = difference;
            }
            return true;
        }

        bool Conflicts(IReadOnlySet<string>? pool)
        {
            if (pool is null) return false;
            foreach (var candidate in pool)
            {
                if (candidate == match) continue;
                var other = candidate.Trim(NameQuotes);
                // Exact names have priority. A sibling at the edited position makes that edit ambiguous across sections.
                if (other == text || SingleDifference(text, other) == index) return true;
            }
            return false;
        }
    }

    private static int SingleDifference(string left, string right)
    {
        if (left.Length != right.Length) return -1;
        int different = -1;
        for (int i = 0; i < left.Length; i++)
        {
            if (left[i] == right[i]) continue;
            if (different >= 0) return -1;
            different = i;
        }
        return different;
    }

    private async Task<string> ReadNameLineAsync(Bitmap frame, Rectangle area, Bitmap mask, int top, int bottom, double scale)
    {
        int padding = (int)Math.Ceiling(6 * scale);
        var line = Rectangle.Intersect(area, new Rectangle(area.X, area.Y + top - padding, area.Width, bottom - top + 1 + padding * 2));
        // The panel is wider than a name. Pass just the contiguous text to single-line OCR.
        int left = -1, right = -1;
        for (int x = 0; x < mask.Width; x++)
        {
            if (right >= 0 && x - right > 12 * scale) break;
            for (int y = top; y <= bottom; y++)
            {
                if (mask.GetPixel(x, y).R == 0) continue;
                if (left < 0) left = x;
                right = x;
                break;
            }
        }
        int end = Math.Min(line.Right, area.Left + right + padding + 1);
        line.X = Math.Max(line.X, area.Left + left - padding);
        line.Width = end - line.X;
        using var crop = frame.Clone(line, PixelFormat.Format24bppRgb);
        double factor = Math.Max(1.5, 1 / scale);
        using var enlarged = new Bitmap(crop, new Size((int)Math.Round(crop.Width * factor), (int)Math.Round(crop.Height * factor)));
        var words = await ocr.RecognizeLineAsync(ImageBytes.Encode(enlarged), 0, 0, enlarged.Width, enlarged.Height);
        return string.Concat(words.OrderBy(t => t.Box.X).Select(t => t.Text.Trim()));
    }

    private static bool Bright(Color p) => p.R >= 190 && p.G >= 190 && p.B >= 190;
    internal static ulong PageStamp(Bitmap image, Layout layout)
    {
        ulong hash = (14695981039346656037UL ^ (uint)layout.ThumbTop) * 1099511628211UL ^ (uint)layout.ThumbBottom;
        var bounds = layout.Names;
        int step = Math.Max(3, bounds.Width / 36);
        for (int y = layout.Title.Top; y < bounds.Bottom; y += step)
        for (int x = bounds.Left; x < bounds.Right; x += step)
            hash = (hash ^ (Bright(image.GetPixel(x, y)) ? 1UL : 0UL)) * 1099511628211UL;
        return hash;
    }
    private static bool Gold(Color p) => p.R >= 175 && p.G >= 124 && p.B < .6 * p.G;
}

internal sealed record RoundEnemyRow(string? Kind, string? Name, double Position, bool Clipped)
{
    internal bool HasHeading { get; init; }
}

internal sealed record RoundEnemyReadResult(string[] Names, string[] Bounties,
    bool StartsAtTop, bool EndsAtBottom, bool HasUnreadRows, string? LastSection, int Retries)
{
    internal IReadOnlyDictionary<string, string> BountyLanes { get; init; } = new Dictionary<string, string>();
    public string[] Leaders { get; init; } = [];
    public string? UnreadTailAnchor { get; init; }
    internal RoundEnemyRow[] Rows { get; init; } = [];
    internal bool HasPortraits { get; init; }
    internal double ViewHeight { get; init; }
    internal bool HasNames => Names.Length > 0 || Bounties.Length > 0 || Leaders.Length > 0;
    internal bool HasProgress => Rows.Length > 0 || HasNames || LeaderContinuation;
    internal bool LeaderContinuation { get; init; }
    internal double ScrollTop { get; init; }
    internal double ScrollBottom { get; init; }

    internal bool FollowsLeader(RoundEnemyReadResult last)
    {
        // The next heading can already be visible below a long leader description.
        if (last.Leaders.Length == 0 || last.Rows[^1].Kind != "领袖" || Rows[0].Kind != "敌人" ||
            last.LastSection is not ("领袖" or "敌人") || last.Leaders.Contains(Rows[0].Name)) return false;
        if (last.ScrollBottom <= last.ScrollTop || ScrollBottom <= ScrollTop) return Rows[0].HasHeading;
        return ScrollTop > last.ScrollTop && ScrollTop <= last.ScrollBottom &&
            Math.Abs((ScrollBottom - ScrollTop) - (last.ScrollBottom - last.ScrollTop)) < .02;
    }

    internal RoundEnemyRow? PreviousPortrait(double position, double top, double bottom)
    {
        if (!HasPortraits || ViewHeight <= 0 || ScrollBottom <= ScrollTop || top <= ScrollTop || top >= ScrollBottom ||
            Math.Abs((bottom - top) - (ScrollBottom - ScrollTop)) >= .02) return null;
        double prior = position + (top - ScrollTop) * ViewHeight / (ScrollBottom - ScrollTop);
        RoundEnemyRow? match = null;
        foreach (var row in Rows)
        {
            if (Math.Abs(row.Position - prior) > .025) continue;
            if (match != null) return null;
            match = row;
        }
        return match;
    }

    internal int OverlapStart(RoundEnemyReadResult last)
    {
        bool thumb = last.ScrollBottom > last.ScrollTop && ScrollBottom > ScrollTop;
        if (thumb && (ScrollTop < last.ScrollTop - .002 || ScrollTop >= last.ScrollBottom)) return -1;
        double travel = thumb ? (ScrollTop - last.ScrollTop) * last.ViewHeight / (last.ScrollBottom - last.ScrollTop) : 0;
        int match = -1;
        for (int i = 0; i < last.Rows.Length; i++)
        {
            int shared = Math.Min(last.Rows.Length - i, Rows.Length);
            if (!thumb)
            {
                // Without a thumb, require two ordered, named rows with the same spacing.
                if (shared < 2 || last.Rows[i].Position < Rows[0].Position - .01) continue;
                travel = last.Rows[i].Position - Rows[0].Position;
            }
            bool aligned = true;
            for (int j = 0; j < shared; j++)
            {
                var old = last.Rows[i + j];
                var next = Rows[j];
                bool sameNameBand = thumb && !last.HasPortraits && !HasPortraits && old.Name != null &&
                    old.Name == next.Name && old.Kind == next.Kind && Math.Abs(old.Position - next.Position) < .008;
                if ((!sameNameBand && Math.Abs(old.Position - travel - next.Position) > (thumb ? .045 : .012)) ||
                    (old.Name != null && next.Name != null && old.Name != next.Name) ||
                    (!thumb && (next.Name == null || old.Name != next.Name || old.Kind != next.Kind)))
                {
                    aligned = false;
                    break;
                }
            }
            if (!aligned) continue;
            if (match >= 0) return -1;
            match = i;
        }
        return match;
    }

    internal static bool OverlapsLeader(RoundEnemyReadResult? previous, double top, double bottom) =>
        previous is { LastSection: "领袖" } &&
        (previous.LeaderContinuation || previous.Leaders.Any(name => name.StartsWith("假想敌：", StringComparison.Ordinal))) &&
        previous.ScrollBottom > previous.ScrollTop && bottom > top &&
        top >= previous.ScrollTop - .002 && top < previous.ScrollBottom &&
        Math.Abs((bottom - top) - (previous.ScrollBottom - previous.ScrollTop)) < .02;
}
