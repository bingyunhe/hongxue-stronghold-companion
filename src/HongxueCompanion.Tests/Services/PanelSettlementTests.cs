using System.Drawing;
using System.Drawing.Imaging;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Tests.Services;

public sealed class PanelSettlementTests
{
    [Fact]
    public void InformationPanelWaitsForMotionThenAStableContentRegion()
    {
        var before = Frame(20);
        var moving = Frame(70);
        var settled = Frame(110);
        var stability = new InformationScrollStability(before);
        Assert.Null(stability.Observe(before, 70));
        Assert.Null(stability.Observe(moving, 150));
        Assert.Null(stability.Observe(moving, 220));
        Assert.Null(stability.Observe(settled, 280));
        Assert.Null(stability.Observe(settled, 399));
        Assert.True(stability.Observe(settled, 400));
    }

    [Fact]
    public async Task DeadlineReturnsTheLatestUnsettledFrame()
    {
        var before = Frame(20);
        var moving = new[] { Frame(70), Frame(110) };
        byte[]? latest = null;
        int n = 0;
        var result = await BanScreenAnalyzer.WaitForScrolledFrameAsync(before,
            () => Task.FromResult<byte[]?>(latest = moving[n++ % 2]), () => true);
        Assert.False(result.Settled);
        Assert.Same(latest, result.Frame);
    }

    [Fact]
    public void EnemyPanelRequiresStableTextAndThumbAndToleratesOneMissingTitle()
    {
        var stability = new RoundEnemyScrollStability(1, 100, 200);
        Assert.False(stability.Observe(1, 100, 200, 100));
        Assert.False(stability.Observe(2, 115, 215, 180));
        Assert.False(stability.Observe(3, 115, 215, 310));
        Assert.True(stability.TolerateMissingTitle());
        Assert.False(stability.Observe(3, 115, 215, 460));
        Assert.False(stability.Observe(3, 117, 217, 590));
        Assert.False(stability.Observe(3, 117, 217, 709));
        Assert.True(stability.Observe(3, 117, 217, 710));
        Assert.True(stability.TolerateMissingTitle());
        Assert.False(stability.TolerateMissingTitle());
    }

    private static byte[] Frame(int brightness)
    {
        using var image = new Bitmap(320, 180, PixelFormat.Format24bppRgb);
        using var graphics = Graphics.FromImage(image);
        graphics.Clear(Color.FromArgb(brightness, brightness, brightness));
        return ImageBytes.Encode(image);
    }
}
