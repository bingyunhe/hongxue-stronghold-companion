namespace HongxueCompanion.Core.Services;

internal sealed class RoundEnemyScrollStability(ulong previous, int previousTop, int previousBottom)
{
    private (ulong Stamp, int Top, int Bottom)? _anchor;
    private long _anchorTick;
    private bool _titleMissing;

    internal void ResetAnchor() => _anchor = null;

    internal bool ObserveStationary(long tick)
    {
        _titleMissing = false;
        var original = (previous, previousTop, previousBottom);
        // Allow more time for delayed wheel delivery than for settling after motion.
        if (_anchor == original) return tick - _anchorTick >= 480;
        _anchor = original;
        _anchorTick = tick;
        return false;
    }

    internal bool TolerateMissingTitle()
    {
        _anchor = null;
        if (_titleMissing) return false;
        _titleMissing = true;
        return true;
    }

    internal bool Observe(ulong stamp, int top, int bottom, long tick)
    {
        _titleMissing = false;
        if (stamp == previous || previousBottom > 0 && top == previousTop && bottom == previousBottom)
        {
            _anchor = null;
            return false;
        }
        var page = (stamp, top, bottom);
        if (_anchor == page) return tick - _anchorTick >= 120;
        _anchor = page;
        _anchorTick = tick;
        return false;
    }
}
