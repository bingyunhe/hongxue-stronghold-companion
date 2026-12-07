using System.Drawing;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Core.Services;

public sealed partial class LiveFieldReader
{
    private void InspectShapes(BmpPixels frame, BoardMatch board, List<FieldMark> marks,
        List<(double X,double Y)> anchors, HashSet<FieldSlot> summons, HashSet<FieldSlot> shields, bool identify,
        IReadOnlyDictionary<FieldSlot, FieldMark>? cached, bool force, bool desertBoss, bool androidBoss, CancellationToken cancellation,
        Dictionary<FieldSlot,SlotReading>? readings, IReadOnlySet<string>? excluded = null, IReadOnlySet<string>? known = null)
    {
        var projection=board.FieldProjection??_maps.Cameras[board.Camera];
        double dx=0,dy=0;
        if (anchors.Count>=2)
        {
            dx=anchors.Select(p=>p.X).Order().ElementAt(anchors.Count/2);
            dy=anchors.Select(p=>p.Y).Order().ElementAt(anchors.Count/2);
        }
        foreach (var (cell,type) in board.Map.AllCells().OrderByDescending(c=>c.Cell.Row))
        {
            if (cell.Row>=4 || !GarrisonMap.CanDeploy(type,false)) continue;
            var slot=new FieldSlot(cell.Col,cell.Row);
            if (summons.Contains(slot)) continue;
            int index=marks.FindIndex(m=>m.Slot==slot);
            FieldMark? mark=index<0?null:marks[index];
            if (force && mark != null && cached?.TryGetValue(slot, out var verified) == true && ReferenceEquals(mark, verified)) continue;
            if (mark?.StandaloneName!=null && mark.Scores?.Count==1 || mark?.ShapeCandidates.Length>0 || !identify && mark!=null) continue;
            cancellation.ThrowIfCancellationRequested();
            var center=projection.Project(cell.Col+.5,cell.Row+.5);
            double tile=Math.Abs(projection.Project(cell.Col+1.5,cell.Row+.5).X-center.X)*frame.Width;
            double x=center.X*frame.Width+dx*tile, y=center.Y*frame.Height+dy*tile;
            bool high=type==BoardCellType.High;
            double floor=y-(high?.18:0)*tile;
            bool crowded=marks.Exists(m=>m.Slot==new FieldSlot(slot.Col,slot.Row+1));
            if (mark?.StandaloneName==null && _shapes.Value.MatchLowPose(frame,x,floor,tile,mark?.Tier??0,crowded,excluded) is { } low)
            {
                var lowFoot=new Point((int)Math.Round(x-.085*tile),(int)Math.Round(floor-.11*tile));
                mark??=new(slot,low.Tier,lowFoot,BodySample(frame,lowFoot,tile,false),null)
                    { Tile=tile,Portrait=BodySample(frame,lowFoot,tile,true) };
                mark=mark with { Tier=low.Tier, StandaloneName=identify && low.Score>=.84?low.Name:null,
                    ShapeCandidates=identify?[low]:[], LowPose=identify?low:null };
                if (index<0) marks.Add(mark); else marks[index]=mark;
                if (readings!=null) readings[slot]=readings[slot] with { Decision="矮小模型轮廓与两处局部配色相符" };
                continue;
            }
            if (mark==null && board.Camera==BoardCamera.Expanded && board.Map.Id=="city" &&
                !ChangedFromEmpty(frame,center.X*frame.Width,center.Y*frame.Height,tile,high,cell.Row==0,_cityField.Empty[slot.ToString()],out _)) continue;
            bool body=FieldBody(frame,x,floor,tile,out bool arrow);
            if (mark==null && !body) continue;
            // When the next row covers the base, the upper and middle bands must
            // independently contain a body. A neighbour's head alone fails this test.
            bool occupied=mark!=null || body && (arrow || crowded);
            var foot=new Point((int)Math.Round(x-.085*tile),(int)Math.Round(floor-.11*tile));
            if (mark==null && occupied && identify && cached != null && _map==board.Map.Id &&
                cached.TryGetValue(slot,out var previous) && previous.Camera==board.Camera &&
                (!force || previous.Foot==foot && previous.Tile==tile && previous.ShapeCenter==(x+.02*tile,floor+.16*tile)) &&
                previous.ShapeCandidates.Length>0)
            {
                var look=BodySample(frame,foot,tile,false);
                if (LiveFieldState.Difference(look,previous.Appearance)<5)
                {
                    marks.Add(previous with { Foot=foot, Tile=tile, Appearance=look });
                    if (readings!=null) readings[slot]=readings[slot] with { Decision="本格人物外观稳定" };
                    continue;
                }
            }
            int tier = mark?.Tier ?? 0;
            var ranked=identify || !occupied ? _shapes.Value.Match(frame,x+.02*tile,floor+.16*tile,tile,tier,cancellation,known:known,excluded:excluded,
                shortlistSize: androidBoss && tier == 0 ? 36 : 24) : [];
            var best=Accepted(ranked);
            if (best == null && androidBoss && mark?.Tier is > 0 && mark.Scores is { Count: >= 2 } mobileColors &&
                ranked is [{ Score: >= .53 } mobileShape, ..] &&
                mobileColors.TryGetValue(mobileShape.Name, out double mobileColor))
            {
                var closest = mobileColors.OrderBy(candidate => candidate.Value).Take(2).ToArray();
                bool colorAgrees = closest[0].Key == mobileShape.Name && closest[1].Value - mobileColor >= 2.5;
                if (mobileColor <= closest[0].Value + 3)
                {
                    // The phone layout's units can sit slightly below the desktop silhouette anchor.
                    foreach (double heightOffset in new[] { .28, .26 })
                    {
                        var alternate = _shapes.Value.Match(frame, x + .02 * tile, floor + heightOffset * tile, tile, mark.Tier,
                            cancellation, known: known, excluded: excluded);
                        if (alternate is not [var shifted, var other, ..] || shifted.Name != mobileShape.Name ||
                            shifted.Score < (colorAgrees ? .54 : .59) ||
                            shifted.Score - other.Score < (colorAgrees ? .06 : .12)) continue;
                        best = shifted;
                        ranked = alternate;
                        break;
                    }
                }
            }
            if (best == null && desertBoss && mark?.Scores is { Count: >= 2 } colors &&
                ranked is [{ Score: >= .54 } shape, var rival, ..])
            {
                var closest = colors.OrderBy(candidate => candidate.Value).Take(2).ToArray();
                double gap = shape.Score - rival.Score;
                bool rivalColorMismatch = colors.TryGetValue(rival.Name, out double rivalError) && rivalError - closest[0].Value >= 6;
                if (closest[0].Key == shape.Name && (gap >= .075 || closest[1].Value - closest[0].Value >= 3 &&
                    (gap >= .03 || rivalColorMismatch)))
                    best = shape;
            }
            const string jessica = "涤火杰西卡";
            // A shield in the row above can cover the owner's badge. Require a
            // clear, independent Jessica silhouette before restoring her tier.
            if (identify && occupied && best == null && mark?.Tier is null or 0 &&
                shields.Contains(new(slot.Col, slot.Row - 1)) && excluded?.Contains(jessica) != true)
            {
                var tierFour = _shapes.Value.Match(frame, x+.02*tile, floor+.16*tile, tile, 4, cancellation,
                    known: new HashSet<string> { jessica }, excluded: excluded);
                if (tierFour is [{ Name: jessica, Score: >= .80 } first, var second, ..] && first.Score - second.Score >= .18)
                {
                    best = first;
                    ranked = tierFour;
                }
            }
            bool visibleShape=ranked.Length>=2 && ranked[0].Score>=.60 && ranked[0].Score-ranked[1].Score>=.08;
            if (!occupied && !visibleShape) continue;
            if (mark==null)
            {
                mark=new(slot,best?.Tier??0,foot,BodySample(frame,foot,tile,false),null)
                    { Tile=tile,Portrait=BodySample(frame,foot,tile,true) };
                if (readings!=null) readings[slot]=readings[slot] with { Decision="人物脚下与身体轮廓匹配" };
            }
            // A clear colour match can confirm a near-threshold silhouette on an occupied tile.
            if (identify && occupied && best == null && mark.StandaloneName == null && mark.Tier > 0 &&
                ranked is [{ Score: >= .58 } silhouette, var runnerUp, ..] && silhouette.Score - runnerUp.Score >= .15 &&
                mark.SpriteName == silhouette.Name && mark.Scores is { Count: >= 2 } spriteScores)
            {
                var colorsByError = spriteScores.OrderBy(pair => pair.Value).Take(2).ToArray();
                if (colorsByError[0].Key == silhouette.Name && colorsByError[0].Value <= 30 &&
                    colorsByError[1].Value - colorsByError[0].Value >= 5)
                    best = silhouette;
            }
            if (identify && occupied && best == null && mark.StandaloneName == null &&
                ranked is [{ Score: >= .60 } whole, var rivalShape, ..] && whole.Score - rivalShape.Score >= .065 &&
                mark.SpriteName == whole.Name)
            {
                // The lower body can remain distinct when a neighbour overlaps the head or weapon.
                var lower = _shapes.Value.Match(frame, x + .02 * tile, floor + .16 * tile, tile, mark.Tier,
                    cancellation, fromY: BodyMidline(mark), known: known, excluded: excluded);
                if (lower is [{ Score: >= .70 } first, var second, ..] &&
                    first.Name == whole.Name && first.Score - second.Score >= .11)
                    best = whole;
            }
            string? name=best?.Name??mark.StandaloneName;
            if (androidBoss && best == null && mark.Tier == 6 && ranked.Length > 0 && ranked.All(c => c.Name != name))
                name = null;
            // A confident-looking sparse pose can belong to a similar operator.
            // When neither colour ranking supports it, leave the identity open.
            if (best==null && name!=null && mark.Scores?.TryGetValue(name,out double error)==true &&
                mark.Scores.Values.Count(v=>v<error)>=4 && ranked.Length>0 && ranked.All(c=>c.Name!=name)) name=null;
            mark=mark with { StandaloneName=name,ShapeCandidates=ranked, ShapeCenter=(x+.02*tile,floor+.16*tile),
                Tier=mark.Tier==0?best?.Tier??0:mark.Tier };
            if (index<0) marks.Add(mark); else marks[index]=mark;
        }
        if (!identify) return;
        if (board.Camera == BoardCamera.Expanded)
        {
            // The full occupancy map determines which part of an overlapped unit is visible.
            for (int i = 0; i < marks.Count; i++)
            {
                var mark = marks[i];
                if (mark.Slot.Bench || mark.StandaloneName != null || mark.ShapeCenter is not { } at ||
                    mark.ShapeCandidates is not [var whole, var rival, ..]) continue;

                if (mark.Tier == 0)
                {
                    bool above = marks.Exists(m => m.Slot == new FieldSlot(mark.Slot.Col, mark.Slot.Row - 1) && !m.Slot.Bench);
                    bool below = marks.Exists(m => m.Slot == new FieldSlot(mark.Slot.Col, mark.Slot.Row + 1));
                    if (!above || !below) continue;
                    var visible = MatchVisibleBody(frame, mark, 0, above, below, cancellation, excluded, known);
                    if (visible is [{ Score: >= .80 } body, var runnerUp, ..] && body.Score - runnerUp.Score >= .18)
                        marks[i] = mark with { StandaloneName = body.Name };
                    continue;
                }

                if (whole.Score - rival.Score < .035 || mark.Scores is not { Count: >= 2 } colors ||
                    !colors.TryGetValue(whole.Name, out double error) || error > 35 ||
                    colors.Any(c => c.Key != whole.Name && c.Value - error < 4)) continue;
                var lower = _shapes.Value.Match(frame, at.X, at.Y, mark.Tile, mark.Tier, cancellation,
                    fromY: BodyMidline(mark), known: known, excluded: excluded);
                if (lower is [{ Score: >= .74 } bodyPart, var second, ..] && bodyPart.Name == whole.Name &&
                    bodyPart.Score - second.Score >= .15)
                    marks[i] = mark with { StandaloneName = whole.Name };
            }
        }
        bool desertBench = board.Camera == BoardCamera.Expanded && board.Map.Id.StartsWith("desert_", StringComparison.Ordinal);
        for (int i=0;i<marks.Count;i++)
        {
            var m=marks[i];
            if (!m.Slot.Bench || m.ShapeCandidates.Length>0) continue;
            bool verifySparse = desertBench && !androidBoss && m.Tier == 4 && m.StandaloneName is { } colorName &&
                m.Scores is { Count: >= 2 } sparse && sparse.TryGetValue(colorName, out double sparseError) &&
                sparse.Any(pair => pair.Key != colorName && pair.Value <= sparseError + 8);
            if (m.StandaloneName != null && !verifySparse) continue;
            cancellation.ThrowIfCancellationRequested();
            var ranked=_shapes.Value.Match(frame,m.Foot.X+.05*m.Tile,m.Foot.Y+.039*m.Tile,m.Tile,m.Tier,cancellation,known:known,excluded:excluded);
            var best = Accepted(ranked);
            if (verifySparse && (best is not { Score: >= .72 } || best.Name == m.StandaloneName || best.Score - ranked[1].Score < .15))
                continue;
            if (best == null && androidBoss)
            {
                var shifted = _shapes.Value.Match(frame, m.Foot.X + .15 * m.Tile, m.Foot.Y + .139 * m.Tile, m.Tile, m.Tier,
                    cancellation, known: known, excluded: excluded);
                if (shifted is [{ Score: >= .65 } anchored, var rival, ..] && anchored.Score - rival.Score >= .12)
                {
                    ranked = shifted;
                    best = anchored;
                }
                else if (m.Scores is { Count: >= 2 } colors && ranked is [var candidate, var other, ..])
                {
                    var closest = colors.OrderBy(entry => entry.Value).Take(2).ToArray();
                    if (candidate.Score >= .64 && candidate.Score - other.Score >= .04 &&
                        colors.TryGetValue(candidate.Name, out double error) && error <= closest[0].Value + 1)
                        best = candidate;
                    else if (closest[1].Value - closest[0].Value >= 7 && other.Name == closest[0].Key &&
                        other.Score >= .59 && candidate.Score - other.Score <= .03)
                        best = other;
                }
            }
            marks[i]=m with { StandaloneName=best?.Name, ShapeCandidates=ranked };
        }
    }

    private static int BodyMidline(FieldMark mark) =>
        (int)Math.Round((Math.Round(mark.Foot.Y-1.22*mark.Tile)+Math.Round(mark.Foot.Y+.32*mark.Tile))/2);

    internal string[] ReviewVisibleParts(BmpPixels frame,FieldMark mark,IReadOnlySet<string> known)
    {
        var center=mark.Slot.Bench ? (mark.Foot.X+.05*mark.Tile,mark.Foot.Y+.039*mark.Tile) : mark.ShapeCenter;
        if (center is not {} at || mark.ShapeCandidates.Length<2) return [];
        int cut=BodyMidline(mark);
        var supported=new List<FieldShapeLibrary.Candidate>();
        foreach (var (from,until) in new[]{(cut,int.MaxValue),(int.MinValue,cut)})
        {
            var ranked=_shapes.Value.Match(frame,at.Item1,at.Item2,mark.Tile,mark.Tier,CancellationToken.None,from,until,known);
            if (ranked.Length>=2 && ranked[0].Score>=.60 && ranked[0].Score-ranked[1].Score>=.065)
                supported.Add(ranked[0]);
        }
        return supported.OrderByDescending(c=>c.Score+(known.Contains(c.Name)?.025:0)).Select(c=>c.Name).Distinct().ToArray();
    }

    internal string? ReviewVisibleBody(BmpPixels frame, FieldMark mark, int badgeTier, IEnumerable<FieldSlot> occupied,
        IReadOnlySet<string>? excluded = null, IReadOnlySet<string>? known = null)
    {
        if (mark.Slot.Bench || mark.Tile <= 0) return null;
        bool above = mark.Slot.Row > 0 && occupied.Contains(new(mark.Slot.Col, mark.Slot.Row - 1));
        bool below = occupied.Contains(new(mark.Slot.Col, mark.Slot.Row + 1));
        bool close = mark.ShapeCandidates is [var first, var second, ..] && first.Score - second.Score < .065;
        if (mark.Tier != 0 && !above && !below && !close) return null;

        var visible = MatchVisibleBody(frame, mark, badgeTier, above, below, CancellationToken.None, excluded, known);
        return visible is [var best, var next, ..] && best.Score >= .65 && best.Score - next.Score >= .065
            ? best.Name : null;
    }

    private FieldShapeLibrary.Candidate[] MatchVisibleBody(BmpPixels frame, FieldMark mark, int badgeTier,
        bool above, bool below, CancellationToken cancellation, IReadOnlySet<string>? excluded, IReadOnlySet<string>? known)
    {
        var (x, y) = mark.ShapeCenter ?? (mark.Foot.X + .05 * mark.Tile, mark.Foot.Y + .039 * mark.Tile);
        int top = (int)Math.Round(mark.Foot.Y - mark.Tile * (above ? .92 : 1.20));
        int bottom = (int)Math.Round(mark.Foot.Y + mark.Tile * (below ? -.10 : .19));
        return _shapes.Value.Match(frame, x, y, mark.Tile, badgeTier, cancellation, top, bottom, known, excluded);
    }

    private static FieldShapeLibrary.Candidate? Accepted(FieldShapeLibrary.Candidate[] ranked) =>
        ranked.Length >= 2 && ranked[0].Score >= .60 &&
        (ranked[0].Score >= .70 && ranked[0].Score - ranked[1].Score >= .065 ||
         ranked[0].Score - ranked[1].Score >= .11)
            ? ranked[0] : null;

    private static bool FieldBody(BmpPixels frame,double cx,double cy,double tile,out bool arrow)
    {
        int head=0,torso=0,feet=0;
        for (int row=0;row<17;row++)
        {
            int y=(int)Math.Round(cy+(-.65+.05*row)*tile),prev=0,edges=0;
            for (int col=0;col<=12;col++)
            {
                int rgb=frame.Color((int)Math.Round(cx+(-.24+.04*col)*tile),y);
                if (col>0 && Math.Abs((rgb>>16)-(prev>>16))+Math.Abs(((rgb>>8)&255)-((prev>>8)&255))+
                    Math.Abs((rgb&255)-(prev&255))>78) edges++;
                prev=rgb;
            }
            if (edges<3) continue;
            if (row<7) head++; else if (row<12) torso++; else feet++;
        }
        arrow=false;
        if (head<4 || torso<4 || feet<3) return false;
        foreach (int facing in new[]{-1,1})
        {
            int orange=0;
            for (int row=-3;row<=5;row++)
            for (int col=5;col<=10;col++)
            {
                int rgb=frame.Color((int)Math.Round(cx+facing*col*.04*tile),(int)Math.Round(cy+row*.035*tile));
                if (IsOrange(rgb)) orange++;
            }
            if (orange>=5) {arrow=true;break;}
        }
        if (!arrow)
        {
            // A downward-facing operator exposes the tip in front of the toes.
            int orange=0;
            for (int row=5;row<=9;row++)
            for (int col=-3;col<=3;col++)
            {
                int rgb=frame.Color((int)Math.Round(cx+col*.035*tile),(int)Math.Round(cy+row*.04*tile));
                if (IsOrange(rgb)) orange++;
            }
            arrow=orange>=5;
        }
        return true;

        static bool IsOrange(int rgb)
        {
            int r=rgb>>16,g=(rgb>>8)&255,b=rgb&255;
            return r>190 && g>.45*r && g<.79*r && b<.23*r;
        }
    }

    private static byte[] BodySample(BmpPixels frame,Point foot,double tile,bool portrait)
    {
        int width=portrait?7:5,height=portrait?8:6;
        var a=new byte[width*height*3];
        for (int row=0;row<height;row++)
        for (int col=0;col<width;col++)
        {
            double dx=(col-width/2)*(portrait?.05:.075)*tile;
            double dy=(portrait?.31+row*.078:.28+row*.075)*tile;
            int x=foot.X+(portrait?(int)Math.Round(dx):(int)dx);
            int y=foot.Y-(portrait?(int)Math.Round(dy):(int)dy);
            int rgb=frame.Color(Math.Clamp(x,0,frame.Width-1),Math.Clamp(y,0,frame.Height-1));
            int at=(row*width+col)*3;
            a[at]=(byte)(rgb>>16);a[at+1]=(byte)(rgb>>8);a[at+2]=(byte)rgb;
        }
        return a;
    }
}

