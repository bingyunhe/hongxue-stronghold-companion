using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace HongxueCompanion.Tests.Views;

public partial class ThemeAndHighlightTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task WpfTestHost_WritesDiagnosticsOnlyForFailures(bool fails, bool recordsManually)
    {
        var name = $"wpf-host-{Guid.NewGuid():N}";
        var error = new InvalidOperationException("WPF host diagnostic probe");
        var automatic = $"failure-{name}_invalid__";
        var manual = $"failure-{name}-manual";

        try
        {
            if (fails)
                Assert.Same(error, await Assert.ThrowsAsync<InvalidOperationException>(Run));
            else
                await Run();

            var files = Directory.GetFiles(TestOutput.Directory, $"failure-{name}*");
            if (!fails)
            {
                Assert.Empty(files);
                return;
            }

            var basename = recordsManually ? manual : automatic;
            Assert.Equal(new[] { basename + ".json", basename + ".png" }, files.Select(Path.GetFileName).Order());
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(TestOutput.Directory, basename + ".json")));
            Assert.Equal(error.Message, json.RootElement.GetProperty("Error").GetString());
            Assert.True(json.RootElement.GetProperty("Window").GetProperty("ActualWidth").GetDouble() > 0);
            Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 },
                File.ReadAllBytes(Path.Combine(TestOutput.Directory, basename + ".png")).Take(8));
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(TestOutput.Directory, $"failure-{name}*"))
                File.Delete(file);
        }

        Task Run() => ui.RunAsync(() =>
        {
            var target = new Border();
            var window = new Window
            {
                Width = 240, Height = 120, Left = 20, Top = 20, Opacity = 0,
                ShowActivated = false, ShowInTaskbar = false, Content = recordsManually ? target : "Diagnostic probe"
            };
            window.Show();
            window.UpdateLayout();
            if (recordsManually)
                WpfTestHost.RecordFailure(error, window, target, $"{name}-manual");
            if (fails) throw error;
        }, $"{name}:invalid/?");
    }
}
