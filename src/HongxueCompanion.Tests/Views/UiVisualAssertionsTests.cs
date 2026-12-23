using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit.Sdk;
using static HongxueCompanion.Tests.Views.UiVisualAssertions;

namespace HongxueCompanion.Tests.Views;

// The WPF collection runs exclusively, including while the results directory is redirected.
[Collection("WPF")]
public sealed class UiVisualAssertionsTests(WpfTestHost ui) : IDisposable
{
    private const string Results = "ASPASSISTANT_TEST_RESULTS_DIR";
    private readonly string? _original = Environment.GetEnvironmentVariable(Results);

    public void Dispose() => Environment.SetEnvironmentVariable(Results, _original);

    private static BitmapSource Image(params uint[] pixels) =>
        BitmapSource.Create(pixels.Length, 1, 96, 96, PixelFormats.Bgra32, null, pixels, pixels.Length * 4);

    [Fact]
    public void AcceptsInclusiveLimitsAndCountsEachPixelOnce()
    {
        var image = Image(0xff000000, 0xff000000);
        AssertImagesEquivalent(image, image, 0, 0);
        AssertImagesEquivalent(image, Image(0xff000000, 0xff100810), 1, 16);
    }

    [Fact]
    public void RejectsTooManyChangedPixels()
    {
        Environment.SetEnvironmentVariable(Results, null);
        var error = Assert.Throws<FailException>(() =>
            AssertImagesEquivalent(Image(0xff000000, 0xff000000), Image(0xff010000, 0xff000001), 1, 1));
        Assert.Contains("diffPixels=2", error.Message);
    }

    [Fact]
    public void RejectsExcessiveRgbDifferenceAndIdentifiesFirstHit()
    {
        Environment.SetEnvironmentVariable(Results, null);
        var error = Assert.Throws<FailException>(() =>
            AssertImagesEquivalent(Image(0, 0xff010203), Image(0, 0xff011303), 1, 16, hitTest: (x, y) => $"Title{x}{y}"));
        Assert.Contains("maxRgbDiff=17", error.Message);
        Assert.Contains("first=(1,0) RGBA (1,2,3,255) -> (1,19,3,255), hit=Title10", error.Message);
    }

    [Fact]
    public void RejectsAnyAlphaDifference()
    {
        Environment.SetEnvironmentVariable(Results, null);
        var error = Assert.Throws<FailException>(() =>
            AssertImagesEquivalent(Image(0xff000000), Image(0xfe000000), 1, 255));
        Assert.Contains("maxAlphaDiff=1", error.Message);
    }

    [Fact]
    public void RejectsDifferentDimensionsAndSavesBothImages()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            Environment.SetEnvironmentVariable(Results, directory.FullName);
            var expected = Image(0xff012345);
            var actual = Image(0xff012345, 0xff123456);
            var error = Assert.Throws<FailException>(() => AssertImagesEquivalent(expected, actual, 1, 255, "size"));
            Assert.Contains("Before: 1x1. After: 2x1", error.Message);
            Assert.Contains("first=(1,0) RGBA outside image", error.Message);
            foreach (var (name, original) in new[] { ("before", expected), ("after", actual) })
            {
                using var stream = File.OpenRead(Path.Combine(directory.FullName, "ui", $"failure-size-{name}.png"));
                AssertImagesEquivalent(original, BitmapFrame.Create(stream), 0, 0);
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public Task RejectsOutsideSamplesBeforeCopyingPixels() => ui.RunAsync(() =>
    {
        var label = new TextBlock { Name = "Title" };
        foreach (var sample in new[] { new Point(-0.1, 0), new Point(1, 0), new Point(0, 1) })
        {
            var error = Assert.Throws<TrueException>(() =>
                VerifyContrast(new Dictionary<string, double>(), "test", Image(0xffffffff), label, label, Brushes.Black, sample));
            Assert.Contains("test (Title) sample", error.Message);
            Assert.Contains("outside 1×1 screenshot", error.Message);
        }
    }, nameof(RejectsOutsideSamplesBeforeCopyingPixels));
}
