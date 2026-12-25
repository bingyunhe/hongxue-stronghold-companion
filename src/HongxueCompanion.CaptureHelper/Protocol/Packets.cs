using static System.Buffers.Binary.BinaryPrimitives;

namespace HongxueCompanion.CaptureHelper;

internal readonly record struct Flow(uint Local, ushort LocalPort, uint Remote, ushort ServerPort)
{
    public static bool Target(int p) => p is >= 6000 and <= 6009 or >= 6100 and <= 6109;
    public static bool Loopback(uint address) => address >> 24 == 127;
    public bool Room => ServerPort < 6100;
    public bool IsLoopback => Loopback(Local) && Loopback(Remote);
    public bool Adb => LocalPort is 5037 or 5555 or 16384 || ServerPort is 5037 or 5555 or 16384
        || IsLoopback && (OtherAdbPort(LocalPort) || OtherAdbPort(ServerPort));
    private static bool OtherAdbPort(ushort port) => port is 7555 or 21503
        || port is >= 5557 and <= 5585 && port % 2 == 1
        || port is >= 16416 and <= 17376 && port % 32 == 0;
}

readonly record struct Segment(Flow Flow, bool Outbound, uint Seq, byte Flags)
{
    public bool Syn => (Flags & 2) != 0;
    public bool Closed => (Flags & 5) != 0;
}

delegate void Deliver(Segment segment, ReadOnlySpan<byte> payload);

static class Packet
{
    public const ulong Ethernet = 1, Wifi = 0x10000, Tunnel = 0x8000, Vm = 0x1000000;
    internal static bool Parse(ReadOnlySpan<byte> data, ulong medium, Deliver deliver) =>
        Parse(data, medium, deliver, false, out _);

    internal static bool Parse(ReadOnlySpan<byte> data, ulong medium, Deliver deliver, bool partial, out int remaining)
    {
        remaining = 0;
        if ((medium & (Ethernet | Wifi | Vm)) != 0)
        {
            int typeOffset = 12;
            if ((medium & Wifi) != 0)
            {
                if (data.Length < 24 || (data[0] & 12) != 8 || (data[1] & 0x40) != 0) return false;
                int header = 24 + ((data[1] & 3) == 3 ? 6 : 0);
                if ((data[0] & 0x80) != 0) header += (data[1] & 0x80) != 0 ? 6 : 2;
                ReadOnlySpan<byte> snap = [0xaa, 0xaa, 3, 0, 0, 0];
                if (data.Length < header + 8 || !data.Slice(header, 6).SequenceEqual(snap)) return false;
                typeOffset = header + 6;
            }
            if (data.Length < typeOffset + 2) return false;
            int type = ReadUInt16BigEndian(data[typeOffset..]);
            data = data[(typeOffset + 2)..];
            while (type is 0x8100 or 0x88a8)
            {
                if (data.Length < 4) return false;
                type = ReadUInt16BigEndian(data[2..]);
                data = data[4..];
            }
            if (type == 0x8864)
            {
                if (data.Length < 8 || data[0] != 0x11 || data[1] != 0 || ReadUInt16BigEndian(data[6..]) != 0x21) return false;
                int size = ReadUInt16BigEndian(data[4..]);
                if (size < 2 || !partial && size > data.Length - 6) return false;
                data = data.Slice(8, Math.Min(data.Length - 8, size - 2));
            }
            else if (type != 0x800) return false;
        }
        else if ((medium & Tunnel) == 0) return false;

        return ParseTcp(data, partial, null, deliver, out remaining);
    }

    internal static bool ParseLoopback(ReadOnlySpan<byte> data, Func<Flow, bool> owned, Deliver deliver) =>
        ParseTcp(data, false, owned, deliver, out _);

    private static bool ParseTcp(ReadOnlySpan<byte> data, bool partial, Func<Flow, bool>? owned, Deliver deliver, out int remaining)
    {
        remaining = 0;
        if (data.Length < 40 || data[0] >> 4 != 4 || data[9] != 6 || (ReadUInt16BigEndian(data[6..]) & 0x3fff) != 0) return false;
        int ihl = (data[0] & 15) * 4, total = ReadUInt16BigEndian(data[2..]);
        if (ihl < 20 || total < ihl + 20 || !partial && total > data.Length) return false;
        uint src = ReadUInt32BigEndian(data[12..]), dst = ReadUInt32BigEndian(data[16..]);
        if (Flow.Loopback(src) != (owned != null) || Flow.Loopback(dst) != (owned != null)) return false;
        if (ihl + 20 > data.Length) return false;
        var tcp = data[ihl..Math.Min(total, data.Length)];
        ushort from = ReadUInt16BigEndian(tcp), to = ReadUInt16BigEndian(tcp[2..]);
        int offset = (tcp[12] >> 4) * 4;
        if (offset < 20 || offset > tcp.Length) return false;
        var forward = new Flow(src, from, dst, to);
        var reverse = new Flow(dst, to, src, from);
        if (forward.Adb) return false;
        bool outbound = owned?.Invoke(forward) ?? Flow.Target(to);
        if (outbound == (owned?.Invoke(reverse) ?? Flow.Target(from))) return false;
        var flow = outbound ? forward : reverse;
        remaining = Math.Max(0, total - data.Length);
        deliver(new(flow, outbound, ReadUInt32BigEndian(tcp[4..]), tcp[13]), tcp[offset..]);
        return true;
    }
}

// NDIS may split one Ethernet packet across callbacks. Retain only its
// direction and next sequence number, never an unclassified fragment body.
internal sealed class Fragments(Deliver deliver)
{
    private const ulong Start = 0x40000000, End = 0x80000000;
    private readonly record struct Key(uint Thread, ushort Cpu, uint Miniport, uint Lower, ushort Id);
    private readonly Dictionary<Key, (Segment Next, long At, int Remaining)> _pending = [];

    internal void Reset() => _pending.Clear();

    static bool SkipString(ReadOnlySpan<byte> data, ref int pos)
    {
        while (pos <= data.Length - 2)
        {
            pos += 2;
            if (ReadUInt16LittleEndian(data[(pos - 2)..]) == 0) return true;
        }
        return false;
    }

    internal void Event(ushort id, ulong keywords, uint thread, ushort cpu, ReadOnlySpan<byte> data)
    {
        if (id is not (1001 or 1003) || data.Length < 12) return;
        var key = new Key(thread, cpu, ReadUInt32LittleEndian(data), ReadUInt32LittleEndian(data[4..]), id);
        bool start = (keywords & Start) != 0, end = (keywords & End) != 0;
        _pending.Remove(key, out var prior);
        if ((keywords & 0x2000000) != 0) return;
        int pos = 8;
        if (id == 1003)
        {
            pos += 4;
            for (int i = 0; i < 3; i++) if (!SkipString(data, ref pos)) return;
            if (pos > data.Length - 4) return;
            uint count = ReadUInt32LittleEndian(data[pos..]);
            pos += 4;
            if (count > (data.Length - pos) / 10) return;
            for (int d = 0; d < count; d++)
            {
                pos += 4;
                for (int i = 0; i < 3; i++) if (!SkipString(data, ref pos)) return;
            }
        }
        if (pos > data.Length - 4) return;
        uint len = ReadUInt32LittleEndian(data[pos..]);
        pos += 4;
        if (len > data.Length - pos) return;
        var part = data.Slice(pos, (int)len);
        ulong medium = keywords & (Packet.Ethernet | Packet.Tunnel | Packet.Wifi | Packet.Vm);
        if (id == 1003) medium |= Packet.Vm;
        if (start && end) { Packet.Parse(part, medium, deliver); return; }
        long now = Environment.TickCount64;
        if (start)
        {
            Segment? next = null;
            if (_pending.Count >= 64)
                foreach (var expired in _pending.Where(p => now - p.Value.At >= 500).ToArray()) _pending.Remove(expired.Key);
            Packet.Parse(part, medium, (segment, payload) =>
            {
                if (segment.Closed || _pending.Count >= 64) return;
                deliver(segment, payload);
                uint seq = segment.Seq + (uint)payload.Length + (segment.Syn ? 1u : 0u);
                next = segment with { Seq = seq, Flags = 0 };
            }, true, out int remaining);
            if (remaining > 0 && next.HasValue) _pending[key] = (next.Value, now, remaining);
        }
        else if (prior.Remaining >= len && len > 0 && now - prior.At < 500 && end == (prior.Remaining == len))
        {
            deliver(prior.Next, part);
            if (!end) _pending[key] = (prior.Next with { Seq = prior.Next.Seq + len }, prior.At, prior.Remaining - (int)len);
        }
    }
}
