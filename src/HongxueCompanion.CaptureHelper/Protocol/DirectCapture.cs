using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using HongxueCompanion.Core.Services.PassiveCapture;
using static System.Buffers.Binary.BinaryPrimitives;

namespace HongxueCompanion.CaptureHelper;

internal readonly record struct Owner(int Pid, long Started, string Path, CaptureState Target);
internal readonly record struct Connection(Flow Flow, Owner Owner);
internal sealed record Selection(CaptureState State, Connection[] Active);

internal static class TcpOwners
{
    [DllImport("iphlpapi.dll")]
    private static extern int GetExtendedTcpTable([Out] byte[]? table, ref int size, bool sort, int family, int kind, int reserved);

    internal static Selection Select(IEnumerable<Connection> rows)
    {
        HashSet<Connection>? proxy = null;
        var direct = new HashSet<Connection>();
        foreach (var row in rows)
        {
            if (row.Flow.Adb) continue;
            if (Flow.Loopback(row.Flow.Local) || Flow.Loopback(row.Flow.Remote))
            {
                if (row.Flow.IsLoopback) (proxy ??= []).Add(row);
                continue;
            }
            if (Flow.Target(row.Flow.ServerPort)) direct.Add(row);
        }
        if (direct.Count == 0 && proxy == null) return new(CaptureState.Waiting, []);
        var owner = (direct.Count > 0 ? direct : proxy!).First().Owner;
        if (direct.Any(c => c.Owner != owner) || proxy?.Any(c => c.Owner != owner) == true ||
            direct.GroupBy(c => c.Flow.Room).Any(group => group.Count() > 1))
            return new(CaptureState.Conflict, []);
        return direct.Count > 0 ? new(owner.Target, [.. direct]) : new(CaptureState.Proxy, [.. proxy!]);
    }

    internal static CaptureState? Target(string name) => name.ToLowerInvariant() switch
    {
        "arknights" => CaptureState.Pc,
        "mumunxdevice" or "mumuvmheadless" or "ld9boxheadless" or "ldboxheadless" => CaptureState.Emulator,
        _ => null
    };

    private static Owner? Identify(int pid, DateTime sampled)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            var name = process.ProcessName;
            if (Target(name) is not { } type || process.StartTime.ToUniversalTime() > sampled) return null;
            string? path = process.MainModule?.FileName;
            if (path == null || !Path.IsPathFullyQualified(path) ||
                !Path.GetFileName(path).Equals(name + ".exe", StringComparison.OrdinalIgnoreCase) || process.HasExited) return null;
            return new(pid, process.StartTime.ToFileTimeUtc(), path, type);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            // An inaccessible or already exited PID cannot establish ownership.
            return null;
        }
    }

    internal static Selection Read()
    {
        int size = 0;
        byte[]? table = null;
        DateTime sampled;
        int error;
        do
        {
            sampled = DateTime.UtcNow;
            error = GetExtendedTcpTable(table, ref size, false, 2, 5, 0);
            if (error == 122) table = new byte[size];
        } while (error == 122);
        if (error != 0) throw new Win32Exception(error);
        var rows = new List<Connection>();
        var owners = new Dictionary<int, Owner?>();
        int count = ReadInt32LittleEndian(table);
        for (int i = 0; i < count; i++)
        {
            var row = table.AsSpan(4 + i * 24, 24);
            if (ReadInt32LittleEndian(row) is not (3 or 4 or 5)) continue;
            var flow = new Flow(ReadUInt32BigEndian(row[4..]), ReadUInt16BigEndian(row[8..]),
                ReadUInt32BigEndian(row[12..]), ReadUInt16BigEndian(row[16..]));
            if (flow.Adb || !Flow.Target(flow.ServerPort) && !Flow.Loopback(flow.Remote)) continue;
            int pid = ReadInt32LittleEndian(row[20..]);
            if (!owners.TryGetValue(pid, out var owner)) owners[pid] = owner = Identify(pid, sampled);
            if (owner.HasValue) rows.Add(new(flow, owner.Value));
        }
        return Select(rows);
    }
}

// All state below is serialized by the capture source. Newly attributed downstream
// data waits for a second owner observation. Unattributed bytes never enter a queue.
internal sealed partial class DirectCapture(Func<Selection> lookup, Action<Envelope> publish,
    Func<uint, ILoopbackReader>? openLoopback = null) : IDisposable
{
    private readonly Dictionary<Flow, Conversation> _streams = [];
    private long _refreshAt, _urgentAt, _generation, _statusSequence;
    private long? _conflictSince;
    private CaptureState _status;
    private Flow? _pendingBattleSyn;
    internal bool HasDirectConnection => _loop == null && _streams.Count != 0;
    internal int DeferredBytes => _streams.Values.Sum(s => s.Bytes);

    internal void Tick(long now)
    {
        if (now >= _refreshAt) Refresh(now);
        foreach (var stream in _streams.Values) stream.Expire(now);
        if (_loop != null) DrainLoopback(now);
    }

    internal void Reset(long now)
    {
        foreach (var stream in _streams.Values) stream.Lost(now);
        _streams.Clear();
        CloseLoopback();
        _pendingBattleSyn = null;
        _conflictSince = null;
        _refreshAt = 0;
    }

    public void Dispose()
    {
        CloseLoopback();
        foreach (var stream in _streams.Values) stream.Clear();
        _streams.Clear();
    }

    private void Refresh(long now)
    {
        var selection = lookup();
        _refreshAt = now + 250;
        bool grace = false;
        if (HasDirectConnection && selection.State == CaptureState.Conflict)
        {
            long deadline = (_conflictSince ??= now) + 1500;
            grace = now < deadline;
            if (grace) _refreshAt = Math.Min(_refreshAt, deadline);
        }
        foreach (var (key, stream) in _streams.ToArray())
        {
            // Bytes received before the second owner check cannot survive an ambiguous lookup.
            if (grace && (stream.Confirmed || !stream.HasTraffic)) continue;
            if (selection.Active.Contains(stream.Connection)) continue;
            stream.Lost(now);
            _streams.Remove(key);
        }
        if (grace) return;
        _conflictSince = null;
        if (selection.State == CaptureState.Proxy)
        {
            SyncLoopback(selection, now);
            return;
        }
        CloseLoopback();
        // A full replacement between polls otherwise looks like one continuous connection.
        if (_streams.Count == 0 && selection.Active.Length != 0 && _status == selection.State)
            SetStatus(CaptureState.Waiting, now);
        SetStatus(selection.State, now);
        foreach (var connection in selection.Active)
        {
            if (_streams.TryGetValue(connection.Flow, out var stream)) stream.Confirm(now);
            else _streams.Add(connection.Flow, new(connection, ++_generation, publish));
        }
    }

    private void SetStatus(CaptureState state, long now)
    {
        if (_status == state) return;
        _status = state;
        publish(new(1, ++_statusSequence, now, new(EventKind.Status, state)));
    }

    internal void Accept(Segment segment, ReadOnlySpan<byte> data, long now)
    {
        if (segment.Flow.IsLoopback) return;
        if (data.IsEmpty && !segment.Syn && !segment.Closed) return;
        // The battle SYN can precede the TCP table entry. Keep only its tuple,
        // and retry on the first reply even inside the ordinary lookup throttle.
        bool syn = !segment.Flow.Room && segment.Outbound && segment.Syn;
        bool reply = !segment.Flow.Room && !segment.Outbound && !data.IsEmpty;
        if (syn) _pendingBattleSyn = segment.Flow;
        bool pending = reply && _pendingBattleSyn == segment.Flow;
        if (pending) _pendingBattleSyn = null;
        _streams.TryGetValue(segment.Flow, out var prior);
        bool roomProved = _loop == null && reply && prior?.Confirmed != true && _streams.Values.Any(s => s.Connection.Flow.Room && s.Confirmed);
        if (now >= _refreshAt || prior == null && (now >= _urgentAt || syn || pending || roomProved) ||
            reply && prior is { Confirmed: false } && (prior.Opening.HasValue || roomProved))
        {
            _urgentAt = now + 25;
            Refresh(now);
        }
        if (!_streams.TryGetValue(segment.Flow, out var stream)) return;
        if (_conflictSince.HasValue && !stream.Confirmed && !segment.Closed) return;
        if (reply && prior != null && prior != stream) return;
        // Both the fresh battle tuple and an established room must identify the
        // very same process instance. A room alone can never admit a payload.
        if (roomProved && !stream.Confirmed && _streams.Values.Any(s => s.Connection.Flow.Room &&
            s.Confirmed && s.Connection.Owner == stream.Connection.Owner)) stream.Confirm(now);
        if (segment.Closed)
        {
            stream.Lost(now);
            _streams.Remove(segment.Flow);
            return;
        }
        if (segment.Outbound && segment.Syn && stream.HasTraffic && stream.Opening != segment.Seq)
        {
            stream.Lost(now);
            _streams.Remove(segment.Flow);
            Refresh(now);
            if (!_streams.TryGetValue(segment.Flow, out stream)) return;
        }
        if (segment.Outbound && segment.Syn) stream.Opening = segment.Seq;
        if (!segment.Outbound && !stream.Confirmed && !data.IsEmpty)
        {
            if (pending) _refreshAt = Math.Min(_refreshAt, now + 25);
            if (DeferredBytes + data.Length > 1536 * 1024) stream.Lost(now);
            else stream.Defer(segment, data, now);
            return;
        }
        stream.Feed(segment, data, now);
    }

    private sealed class Conversation
    {
        internal Connection Connection { get; }
        internal uint? Opening;
        internal bool HasTraffic { get; private set; }
        internal bool Confirmed => _uploads.Confirmed;
        private readonly Frames _uploads;
        internal int Bytes { get; private set; }
        private readonly Queue<(Segment Segment, byte[] Data, long At)> _early = [];
        private readonly TcpSide _up, _down;
        private readonly GameDecoder _decoder = new();
        private readonly Action<Envelope> _publish;
        private readonly long _generation;
        private long _sequence;
        private bool _incomplete;
        private readonly LoopbackProbe? _probe;
        internal bool Ignored { get; private set; }
        internal bool? Channel => _probe is { Verified: true } ? _probe.Room : null;

        internal Conversation(Connection connection, long generation, Action<Envelope> publish)
        {
            Connection = connection;
            _generation = generation;
            _publish = publish;
            if (connection.Flow.IsLoopback) _probe = new();
            _uploads = new(true, connection.Flow.Room, Upload, Gap, _probe);
            _up = new(true, _uploads, Gap);
            _down = new(false, new(false, connection.Flow.Room, Download, Gap, _probe), Gap);
        }

        private void Gap() => _incomplete = true;
        private void Emit(CaptureEvent? e, long now)
        {
            if (e != null && !_incomplete) _publish(new(_generation, ++_sequence, now, e));
        }
        private void Upload(int id, ReadOnlySpan<byte> data, long now)
        {
            if (id == 341)
            {
                try { Emit(_decoder.Hits(data, now), now); }
                catch (InvalidDataException) { return; }
                return;
            }
            if (id == 303)
            {
                CaptureEvent plan;
                try { plan = GameDecoder.DecodePlan(data); }
                catch (InvalidDataException) { return; }
                Emit(plan, now);
                return;
            }
            if (id == 355) Emit(_decoder.Flush(now, true), now);
            var e = _decoder.Request(id, now);
            if (_probe is not { Verified: false }) Emit(e, now);
        }
        private void Download(int id, ReadOnlySpan<byte> data, long now)
        {
            try
            {
                if (id is 300 or 302 or 306 or 354) Emit(_decoder.Flush(now, true), now);
                var e = _decoder.Decode(id, data, now);
                if (_probe != null && !_incomplete && (e != null || id is 306 or 328)) _probe.Verified = true;
                Emit(e, now);
            }
            catch (InvalidDataException) when (id is 310 or 344 or 348 or 366) { }
            catch (InvalidDataException) { Gap(); }
        }

        internal void Feed(Segment segment, ReadOnlySpan<byte> data, long now)
        {
            HasTraffic = true;
            (segment.Outbound ? _up : _down).Feed(segment.Seq, segment.Syn, data, now);
            if (_incomplete) Lost(now);
        }

        internal void Defer(Segment segment, ReadOnlySpan<byte> data, long now)
        {
            HasTraffic = true;
            if (_early.Count >= 128 || Bytes + data.Length > Frames.MaxBody) { Lost(now); return; }
            _early.Enqueue((segment, data.ToArray(), now));
            Bytes += data.Length;
        }

        internal void Confirm(long now)
        {
            if (Confirmed) return;
            _uploads.Confirmed = true;
            Expire(now);
            while (_early.TryDequeue(out var part))
            {
                Bytes -= part.Data.Length;
                try { Feed(part.Segment, part.Data, part.At); }
                finally { Array.Clear(part.Data); }
            }
        }

        internal void Expire(long now)
        {
            _down.Expire(now);
            if (!_incomplete) Emit(_decoder.Flush(now), now);
            if (_incomplete || _early.TryPeek(out var first) && now - first.At >= 500) Lost(now);
        }

        internal void Clear()
        {
            while (_early.TryDequeue(out var part)) Array.Clear(part.Data);
            Bytes = 0;
            _up.Reset();
            _down.Reset();
            _decoder.Reset();
            _incomplete = false;
        }

        internal void Lost(long now)
        {
            if (!_incomplete) Emit(_decoder.Flush(now, true), now);
            Clear();
            if (_probe != null)
            {
                Ignored = true;
                if (!_probe.Verified) return;
                _probe.Verified = false;
            }
            Emit(new((_probe?.Room ?? Connection.Flow.Room) ? EventKind.RoomLost : EventKind.BattleLost), now);
        }
    }
}
