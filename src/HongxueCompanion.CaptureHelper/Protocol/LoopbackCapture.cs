using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using HongxueCompanion.Core.Services.PassiveCapture;
using static System.Buffers.Binary.BinaryPrimitives;

namespace HongxueCompanion.CaptureHelper;

internal interface ILoopbackReader : IDisposable
{
    int Read(Span<byte> packet);
}

// The ETW consumer drains these sockets under its existing gate. No background
// receive or callback can outlive the selected game process or the helper.
internal sealed class LoopbackCapture : ILoopbackReader
{
    private readonly Socket _socket;
    private readonly SocketAddress _sender = new(AddressFamily.InterNetwork);

    internal LoopbackCapture(uint address)
    {
        if (!Flow.Loopback(address)) throw new ArgumentOutOfRangeException(nameof(address));
        Span<byte> ip = stackalloc byte[4];
        WriteUInt32BigEndian(ip, address);
        _socket = new(AddressFamily.InterNetwork, SocketType.Raw, ProtocolType.IP);
        try
        {
            _socket.Bind(new IPEndPoint(new IPAddress(ip), 0));
            _socket.IOControl(IOControlCode.ReceiveAll, BitConverter.GetBytes(1), null); // SIO_RCVALL, RCVALL_ON
            _socket.Blocking = false;
        }
        catch
        {
            _socket.Dispose();
            throw;
        }
    }

    public int Read(Span<byte> packet)
    {
        if (!_socket.Poll(0, SelectMode.SelectRead)) return 0;
        try { return _socket.ReceiveFrom(packet, SocketFlags.None, _sender); }
        catch (SocketException e) when (e.SocketErrorCode == SocketError.WouldBlock) { return 0; }
    }

    public void Dispose() => _socket.Dispose();
}

internal sealed partial class DirectCapture
{
    private sealed class LoopSession(Owner owner)
    {
        internal Owner Owner { get; } = owner;
        internal readonly Dictionary<uint, ILoopbackReader?> Readers = [];
        internal readonly byte[] PacketBuffer = new byte[ushort.MaxValue];
    }

    private LoopSession? _loop;

    private void CloseLoopback()
    {
        if (_loop == null) return;
        foreach (var reader in _loop.Readers.Values) reader?.Dispose();
        _loop = null;
    }

    private void SyncLoopback(Selection selection, long now)
    {
        if (selection.Active.Length == 0)
        {
            CloseLoopback();
            SetStatus(CaptureState.Proxy, now);
            return;
        }
        var owner = selection.Active[0].Owner;
        if (_loop?.Owner != owner) CloseLoopback();
        _loop ??= new(owner);
        var readers = _loop.Readers;
        var addresses = new HashSet<uint>();
        foreach (var (flow, _) in selection.Active)
        {
            addresses.Add(flow.Local);
            addresses.Add(flow.Remote);
        }
        foreach (var address in readers.Keys.Where(a => !addresses.Contains(a)).ToArray())
        {
            readers[address]?.Dispose();
            readers.Remove(address);
        }
        foreach (var address in addresses)
        {
            if (readers.ContainsKey(address)) continue;
            try { readers[address] = openLoopback == null ? new LoopbackCapture(address) : openLoopback(address); }
            catch (Exception e) when (e is Win32Exception or UnauthorizedAccessException)
            {
                // SocketException is a Win32Exception. Do not retry a denied
                // binding every tick while this address remains selected.
                readers[address] = null;
            }
        }
        foreach (var connection in selection.Active)
        {
            var flow = connection.Flow;
            if (readers[flow.Local] == null && readers[flow.Remote] == null) continue;
            if (_streams.TryGetValue(flow, out var stream)) stream.Confirm(now);
            else _streams.Add(flow, new(connection, ++_generation, PublishLoopback));
        }
        LoopbackStatus(now);
    }

    private void PublishLoopback(Envelope frame)
    {
        if (frame.Event.Kind is EventKind.RoomLost or EventKind.BattleLost)
        {
            publish(frame);
            return;
        }
        LoopbackStatus(frame.Timestamp);
        if (_status is CaptureState.LoopbackPc or CaptureState.LoopbackEmulator) publish(frame);
    }

    private void LoopbackStatus(long now)
    {
        int rooms = 0, battles = 0;
        foreach (var stream in _streams.Values)
        {
            if (stream.Channel == true) rooms++;
            else if (stream.Channel == false) battles++;
        }
        var state = rooms > 1 || battles > 1 ? CaptureState.Conflict :
            rooms + battles == 0 ? CaptureState.Proxy :
            _loop!.Owner.Target == CaptureState.Pc ? CaptureState.LoopbackPc : CaptureState.LoopbackEmulator;
        SetStatus(state, now);
    }

    private void DrainLoopback(long now)
    {
        var session = _loop!;
        if (session.Readers.Values.All(r => r == null)) return;
        Func<Flow, bool> owned = _streams.ContainsKey;
        Deliver deliver = Receive;
        // Bound work under the ETW gate even if unrelated local services are busy.
        foreach (var (address, reader) in session.Readers.ToArray())
        {
            if (reader == null) continue;
            for (int i = 0; i < 128; i++)
            {
                if (session != _loop || session.Readers.GetValueOrDefault(address) != reader) return;
                int count;
                try { count = reader.Read(session.PacketBuffer); }
                catch (Exception e) when (e is Win32Exception or UnauthorizedAccessException)
                {
                    reader.Dispose();
                    session.Readers[address] = null;
                    foreach (var (flow, stream) in _streams)
                        if (session.Readers.GetValueOrDefault(flow.Local) == null && session.Readers.GetValueOrDefault(flow.Remote) == null)
                            stream.Lost(now);
                    break;
                }
                if (count == 0) break;
                var packet = session.PacketBuffer.AsSpan(0, count);
                try
                {
                    if (!Packet.ParseLoopback(packet, owned, deliver) && now >= _urgentAt)
                    {
                        // A battle socket can open while the room socket is live.
                        _urgentAt = now + 50;
                        Refresh(now);
                        if (session == _loop) Packet.ParseLoopback(packet, owned, deliver);
                    }
                }
                finally { packet.Clear(); }
            }
        }
        if (session == _loop) LoopbackStatus(now);

        void Receive(Segment segment, ReadOnlySpan<byte> data)
        {
            if (data.IsEmpty && !segment.Syn && !segment.Closed) return;
            var flow = segment.Flow;
            var stream = _streams[flow];
            if (segment.Closed) { stream.Lost(now); return; }
            if (segment.Outbound && segment.Syn && stream.HasTraffic && stream.Opening != segment.Seq)
            {
                stream.Lost(now);
                _streams.Remove(flow);
                Refresh(now);
                return;
            }
            if (stream.Ignored) return;
            if (!stream.Confirmed)
            {
                // Never defer a proxy payload. Re-read the PID and creation
                // time before the very first byte is offered to a probe.
                Refresh(now);
                if (session != _loop || _streams.GetValueOrDefault(flow) != stream || !stream.Confirmed) return;
            }
            if (segment.Outbound && segment.Syn) stream.Opening = segment.Seq;
            stream.Feed(segment, data, now);
        }
    }
}
