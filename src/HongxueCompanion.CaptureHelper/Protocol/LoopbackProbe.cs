namespace HongxueCompanion.CaptureHelper;

// A proxy can split or coalesce its handshake and the first game frame. Keep
// only counters, never the CONNECT authority, HTTP headers or SOCKS credentials.
internal sealed class ProxyPrefix(bool outbound)
{
    private const int Limit = 1024;
    private enum Step
    {
        Start, Http, Methods, Method, Socks, AuthUser, AuthPassword, AuthResult, Command,
        Reserved, AddressType, DomainSize, Address, Done
    }

    private Step _step;
    private int _seen, _skip, _end;
    internal bool Skip(ref ReadOnlySpan<byte> data)
    {
        while (!data.IsEmpty && _step != Step.Done)
        {
            byte b = data[0];
            if (_step == Step.Start && b == 0)
            {
                _step = Step.Done;
                break;
            }
            if (++_seen > Limit) return false;
            data = data[1..];
            if (_skip > 0)
            {
                if (--_skip == 0 && _step == Step.Address) _step = Step.Done;
                continue;
            }
            switch (_step)
            {
                case Step.Start:
                    if (b == 5) _step = outbound ? Step.Methods : Step.Method;
                    else if (b == (outbound ? 'C' : 'H')) _step = Step.Http;
                    else return false;
                    break;
                case Step.Http:
                    ReadOnlySpan<byte> prefix = outbound ? "CONNECT "u8 : "HTTP/1.1 200 "u8;
                    bool http10 = !outbound && _seen == 8 && b == '0';
                    if (_seen <= prefix.Length && b != prefix[_seen - 1] && !http10) return false;
                    _end = b == "\r\n\r\n"u8[_end] ? _end + 1 : b == '\r' ? 1 : 0;
                    if (_end == 4) _step = Step.Done;
                    break;
                case Step.Methods:
                    if (b == 0) return false;
                    _skip = b;
                    _step = Step.Socks;
                    break;
                case Step.Method:
                    if (b is not (0 or 2)) return false;
                    _step = Step.Socks;
                    break;
                case Step.Socks:
                    if (b == 5) _step = Step.Command;
                    else if (b == 1) _step = outbound ? Step.AuthUser : Step.AuthResult;
                    else return false;
                    break;
                case Step.AuthUser:
                case Step.AuthPassword:
                    if (b == 0) return false;
                    _skip = b;
                    _step = _step == Step.AuthUser ? Step.AuthPassword : Step.Socks;
                    break;
                case Step.AuthResult:
                    if (b != 0) return false;
                    _step = Step.Socks;
                    break;
                case Step.Command:
                    if (b != (outbound ? 1 : 0)) return false;
                    _step = Step.Reserved;
                    break;
                case Step.Reserved:
                    if (b != 0) return false;
                    _step = Step.AddressType;
                    break;
                case Step.AddressType:
                    if (b is not (1 or 3 or 4)) return false;
                    _step = b == 3 ? Step.DomainSize : Step.Address;
                    _skip = b switch { 1 => 6, 4 => 18, _ => 0 };
                    break;
                case Step.DomainSize:
                    if (b == 0) return false;
                    _skip = b + 2;
                    _step = Step.Address;
                    break;
            }
        }
        return true;
    }
}

internal sealed class LoopbackProbe
{
    internal bool? Room { get; private set; }
    internal bool Verified { get; set; }
    private bool _upBeat, _downBeat, _auth;
    private int _unknown;

    internal bool Accept(bool outbound, int length, int id)
    {
        if (id == 5 && outbound) { _auth = true; return true; }
        if ((uint)length > Frames.MaxBody || id is <= 0 or > 65535) return false;
        if (id is 1 or 2)
        {
            if (length != 12 || id != (outbound ? 1 : 2)) return false;
            if (outbound) _upBeat = true;
            else _downBeat = true;
            return true;
        }
        if (!outbound && id is 802 or 300 or 302 or 306 or 328 or 354)
        {
            if (length == 0 || Room.HasValue && Room.Value != (id == 802)) return false;
            Room = id == 802;
            return true;
        }
        if (Verified && (outbound ? id == 341 : id is 310 or 344 or 348 or 366))
            return Room == false && length > 0;
        if (Verified || outbound && id is 317 or 327 or 355) return true;
        // Skip only bounded control traffic after an authentication request or
        // bidirectional heartbeat. Never scan an arbitrary payload for an anchor.
        return (_auth || _upBeat && _downBeat) && (_unknown += length + 8) <= 1024;
    }
}
