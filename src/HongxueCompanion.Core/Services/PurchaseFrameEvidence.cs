using System.Security.Cryptography;

namespace HongxueCompanion.Core.Services;

internal sealed class PurchaseFrameEvidence(long tick, byte[] frame)
{
    internal const int MinimumSpanMs = 120;
    internal long Tick { get; } = tick;
    private readonly byte[] _digest = SHA256.HashData(frame);

    internal bool IsFollowUp(long tick, byte[] frame) =>
        tick - Tick >= MinimumSpanMs && !SHA256.HashData(frame).AsSpan().SequenceEqual(_digest);
}
