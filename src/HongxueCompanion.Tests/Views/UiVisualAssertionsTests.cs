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
    private const string Shots = "ASPASSISTANT_SAVE_UI_SHOTS";
    private readonly string? _original = Environment.GetEnvironmentVariable(Results);
    private readonly string? _originalShots = Environment.GetEnvironmentVariable(Shots);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(Results, _original);
        Environment.SetEnvironmentVariable(Shots, _originalShots);
    }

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
            var expected = Image(0xff012345);
            var actual = Image(0xff012345, 0xff123456);
            VerifyOptionalScreenshots(expected, directory.FullName);

            Environment.SetEnvironmentVariable(Results, directory.FullName);
            Environment.SetEnvironmentVariable(Shots, "off");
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

    private static void VerifyOptionalScreenshots(BitmapSource image, string root)
    {
        var boss = Path.Combine(root, "boss-damage", "day.png");
        var timeline = Path.Combine(root, "timeline", "night.png");
        foreach (var setting in new[] { null, " ", "0", "false", "NONE", " off " })
        {
            Environment.SetEnvironmentVariable(Shots, setting);
            SaveOptional(image, boss, "boss-damage");
            Assert.Empty(Directory.EnumerateFileSystemEntries(root));
        }

        Environment.SetEnvironmentVariable(Shots, " BoSs-Damage ");
        SaveOptional(image, boss, "boss-damage");
        SaveOptional(image, timeline, "timeline");
        Assert.True(File.Exists(boss));
        Assert.False(Directory.Exists(Path.GetDirectoryName(timeline)));
        Assert.True(ShouldSaveScreenshot(Path.Combine(TestOutput.Directory, "boss-damage", "day", "a.png")));
        Assert.False(ShouldSaveScreenshot(Path.Combine(TestOutput.Directory, "whats-new", "boss-damage.png")));
        Environment.SetEnvironmentVariable(Shots, "boss-damage, ; whats-new ; live-slot");
        Assert.True(ShouldSaveScreenshot(Path.Combine(TestOutput.Directory, "live-slot-menu.png")));
        Assert.True(ShouldSaveScreenshot(Path.Combine(TestOutput.Directory, "whats-new", "day.png")));
        Assert.False(ShouldSaveScreenshot(Path.Combine(TestOutput.Directory, "timeline", "day.png")));

        foreach (var setting in new[] { "1", "TRUE", "*", " All " })
        {
            Environment.SetEnvironmentVariable(Shots, setting);
            Assert.True(ShouldSaveScreenshot(timeline));
        }
        SaveOptional(image, timeline);
        using var stream = File.OpenRead(timeline);
        AssertImagesEquivalent(image, BitmapFrame.Create(stream), 0, 0);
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
