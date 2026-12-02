namespace HongxueCompanion.Core.Services;

internal sealed class InformationScrollStability(byte[] before)
{
    private readonly byte[] _before = Sample(before);
    private byte[]? _anchor;
    private long _anchorTick;

    // True means stable progress. False means a stable unchanged panel at the expected wait.
    internal bool? Observe(byte[] frame, long tick)
    {
        var sample = Sample(frame);
        if (sample.Length == 0 || _before.Length == 0) return null;
        bool moved = LiveFieldState.Difference(sample, _before) > 4;
        if (_anchor is null || LiveFieldState.Difference(sample, _anchor) > 2)
        {
            _anchor = sample;
            _anchorTick = tick;
            return null;
        }
        return tick - _anchorTick >= 120 && (moved || tick >= 350) ? moved : null;
    }

    private static byte[] Sample(byte[] frame)
    {
        if (BmpPixels.TryRead(ImageBytes.ToBmp(frame)) is not { } pixels) return [];
        // Sample the scrolling text and icons, away from the title and the right-side controls.
        var sample = new byte[32 * 32];
        for (int row = 0; row < 32; row++)
        for (int column = 0; column < 32; column++)
            sample[row * 32 + column] = (byte)pixels.Gray(
                pixels.Width * (8 * 32 + 52 * column) / 3200,
                pixels.Height * (25 * 32 + 62 * row) / 3200);
        return sample;
    }
}
