using static System.Buffers.Binary.BinaryPrimitives;
using HongxueCompanion.Core.Services.PassiveCapture;

namespace HongxueCompanion.CaptureHelper;

internal delegate void FrameHandler(int id, ReadOnlySpan<byte> payload, long now);

internal sealed class Frames(bool outbound, bool room, FrameHandler receive, Action lost, LoopbackProbe? probe = null)
{
    private readonly ProxyPrefix? _prefix = probe == null ? null : new(outbound);
    internal bool Probing => probe is { Verified: false };
    internal bool Confirmed { get; set; }
    internal const int MaxBody = 1 << 20;
    private readonly byte[] _header = new byte[8];
    private int _used, _id;
    private long _remaining;
    private byte[]? _body;
    private bool _aligned;

    internal int Buffered => _used + (_body?.Length ?? 0);

    internal void Reset(bool syn)
    {
        _aligned = syn;
        _used = _id = 0;
        _remaining = 0;
        Array.Clear(_header);
        if (_body != null) Array.Clear(_body);
        _body = null;
    }

    internal void Append(ReadOnlySpan<byte> block, long now)
    {
        if (_prefix != null && !_prefix.Skip(ref block)) { lost(); return; }
        while (!block.IsEmpty)
        {
            if (_remaining == 0)
            {
                // After CONNECT/SOCKS, TLS is common. Reject its first byte
                // without retaining even a partial record in the frame header.
                if (probe != null && _used == 0 && block[0] != 0) { lost(); return; }
                int copy = Math.Min(8 - _used, block.Length);
                block[..copy].CopyTo(_header.AsSpan(_used));
                block = block[copy..];
                _used += copy;
                if (_used < 8) return;
                int length = ReadInt32BigEndian(_header);
                int id = ReadInt32BigEndian(_header.AsSpan(4));
                if (probe != null)
                {
                    if (!probe.Accept(outbound, length, id)) { lost(); return; }
                    _aligned = true;
                }
                if (outbound && id == 5)
                {
                    // Never search an authentication body for a new anchor,
                    // even when its length exceeds the normal decoder limit.
                    _remaining = unchecked((uint)length);
                    _aligned = true;
                    _used = _id = 0;
                    continue;
                }
                bool heartbeat = id == (outbound ? 1 : 2) && length == 12;
                bool isRoom = probe == null ? room : probe.Room == true;
                bool downstream = !outbound && (isRoom ? id == 802 : id is 300 or 302 or 306 or 328 or 354);
                bool action = outbound && !isRoom && id is 317 or 327 or 355;
                bool anchor = heartbeat || downstream;
                // Numeric combat deltas cannot establish alignment or prove a proxy channel.
                downstream |= !outbound && !isRoom && !Probing && _aligned && id is 310 or 344 or 348 or 366;
                if ((uint)length > MaxBody || id is <= 0 or > 65535 ||
                    id is 1 or 2 && !heartbeat || !_aligned && !anchor)
                {
                    if (_aligned) lost();
                    _aligned = false;
                    _header.AsSpan(1).CopyTo(_header);
                    _used = 7;
                    continue;
                }
                _aligned = true;
                _used = 0;
                _remaining = length;
                // Only confirmed battles expose plans and combat steps. Actions remain ID-only.
                bool plan = outbound && !isRoom && id is 303 or 341 && Confirmed && !Probing;
                _id = downstream || action || plan ? id : 0;
                _body = downstream || plan ? new byte[length] : null;
            }
            int take = (int)Math.Min(_remaining, block.Length);
            if (_body != null) block[..take].CopyTo(_body.AsSpan(_body.Length - (int)_remaining));
            block = block[take..];
            _remaining -= take;
            if (_remaining > 0 || _id == 0) continue;
            try { receive(_id, _body, now); }
            finally
            {
                if (_body != null) Array.Clear(_body);
                _body = null;
            }
        }
    }
}

internal sealed class TcpSide(bool outbound, Frames frames, Action lost)
{
    private readonly Dictionary<uint, byte[]> _pending = [];
    private uint? _next, _syn;
    private long _gapSince;
    internal int Buffered { get; private set; }

    internal void Reset()
    {
        foreach (var bytes in _pending.Values) Array.Clear(bytes);
        _pending.Clear();
        _next = _syn = null;
        Buffered = 0;
        frames.Reset(false);
    }

    internal void Expire(long now)
    {
        if (_pending.Count == 0 || now - _gapSince < 500) return;
        Reset();
        lost();
    }

    internal void Feed(uint seq, bool syn, ReadOnlySpan<byte> data, long now)
    {
        Expire(now);
        if (syn)
        {
            if (_syn != seq)
            {
                if (_next != null) lost();
                Reset();
                _syn = seq;
                frames.Reset(true);
                _next = seq + 1;
            }
            seq++;
        }
        if (data.IsEmpty) return;
        _next ??= seq;
        int delta = unchecked((int)(seq - _next.Value));
        // Validate overlaps before publishing any frame from the gap filler.
        foreach (var (queuedSeq, queued) in _pending)
        {
            int offset = unchecked((int)(queuedSeq - seq));
            if (offset <= -queued.Length || offset >= data.Length) continue;
            int start = Math.Max(0, offset), other = Math.Max(0, -offset);
            int count = Math.Min(data.Length - start, queued.Length - other);
            if (data.Slice(start, count).SequenceEqual(queued.AsSpan(other, count))) continue;
            Reset();
            lost();
            return;
        }
        if (delta > 0)
        {
            // An out-of-order upload might be the middle of an authentication
            // message. Never cache it, even for a previously identified socket.
            _pending.TryGetValue(seq, out var prior);
            int addedBytes = Math.Max(0, data.Length - (prior?.Length ?? 0));
            if (outbound || frames.Probing || delta > Frames.MaxBody || addedBytes > Frames.MaxBody - Buffered ||
                prior == null && _pending.Count >= 128)
            {
                Reset();
                lost();
                _next = seq + (uint)data.Length;
                return;
            }
            if (_pending.Count == 0) _gapSince = now;
            if (addedBytes == 0) return;
            if (prior != null) Array.Clear(prior);
            _pending[seq] = data.ToArray();
            Buffered += addedBytes;
            return;
        }
        Consume(seq, data, now);
        while (_pending.Count != 0)
        {
            var ready = _pending.FirstOrDefault(pair => unchecked((int)(pair.Key - _next.Value)) <= 0);
            if (ready.Value == null) break;
            _pending.Remove(ready.Key);
            Buffered -= ready.Value.Length;
            try { Consume(ready.Key, ready.Value, now); }
            finally { Array.Clear(ready.Value); }
        }
    }

    private void Consume(uint seq, ReadOnlySpan<byte> data, long now)
    {
        uint trim = _next!.Value - seq;
        if (trim >= data.Length) return;
        frames.Append(data[(int)trim..], now);
        _next = seq + (uint)data.Length;
    }
}
