using System.Drawing;
using System.Drawing.Imaging;
using HongxueCompanion.App.Converters;

namespace HongxueCompanion.Tests.Views;

public class LocalPathToImageConverterTests
{
    [Theory]
    [InlineData(512, true)]
    [InlineData(256, false)]
    [InlineData(128, false)]
    [InlineData(32, true)]
    public void CachedIconCapsWidthAndPreservesAspectRatio(int width, bool png)
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + (png ? ".png" : ".jpg"));
        try
        {
            using (var source = new Bitmap(width, width / 2))
                source.Save(path, png ? ImageFormat.Png : ImageFormat.Jpeg);
            var icon = LocalPathToImageConverter.LoadCached(path);
            Assert.NotNull(icon);
            Assert.Equal(Math.Min(128, width), icon.PixelWidth);
            Assert.Equal(Math.Min(128, width) / 2, icon.PixelHeight);
            Assert.Equal(width > 128 ? 128 : 0, icon.DecodePixelWidth);
            Assert.True(icon.IsFrozen);
            Assert.Same(icon, LocalPathToImageConverter.LoadCached(path));
        }
        finally { File.Delete(path); }
    }
}
