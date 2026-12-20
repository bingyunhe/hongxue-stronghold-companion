using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HongxueCompanion.App;
using HongxueCompanion.App.Controls;
using HongxueCompanion.Core.Interop;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.Tests.Views;

// WPF permits only one Application per test process. All cases use this STA dispatcher.
[CollectionDefinition("WPF", DisableParallelization = true)]
public sealed class WpfCollection : ICollectionFixture<WpfTestHost>;

public sealed class WpfTestHost : IAsyncLifetime
{
    private readonly TaskCompletionSource<Dispatcher> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Thread _thread;
    private string? _timedOutScenario;
    [ThreadStatic] private static bool _failureRecorded;

    public WpfTestHost()
    {
        _thread = new Thread(() =>
        {
            try
            {
                var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                HongxueCompanion.App.Controls.PanelToolTip.RegisterForAllElements();
                foreach (var resource in new[] { "Themes/Terminal.Dark.xaml", "Styles.xaml", "Logo.xaml" })
                    application.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri($"/HongxueCompanion;component/Resources/{resource}", UriKind.Relative)
                    });
                _ready.SetResult(application.Dispatcher);
                application.Run();
                _stopped.SetResult();
            }
            catch (Exception error)
            {
                _ready.TrySetException(error);
                _stopped.TrySetException(error);
            }
        }) { IsBackground = true, Name = "WPF test dispatcher" };
        _thread.SetApartmentState(ApartmentState.STA);
    }

    public async Task InitializeAsync()
    {
        _thread.Start();
        await _ready.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    public async Task RunAsync(Action test, string name, int timeoutSeconds = 60)
    {
        if (_timedOutScenario is not null)
            throw new InvalidOperationException($"WPF dispatcher is blocked by timed-out scenario {_timedOutScenario}.");
        var dispatcher = await _ready.Task;
        var operation = dispatcher.InvokeAsync(() =>
        {
            // Existing synchronous helpers load data before pumping UI events.
            // Keep their original null context; helpers needing UI continuations install their own.
            var context = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(null);
            HongxueCompanion.App.Windows.WindowUiScale.Initialize(new SidebarAppearance());
            ThemeManager.Apply(GameShopTheme.Terminal, true);
            _failureRecorded = false;
            try { test(); }
            catch (Exception error)
            {
                if (!_failureRecorded && Application.Current.Windows.Cast<Window>()
                    .Where(window => window.IsVisible).MaxBy(window => window.IsActive) is { } window)
                    RecordFailure(error, window, null, SanitizeScenarioName(name));
                throw;
            }
            finally
            {
                foreach (var window in Application.Current.Windows.Cast<Window>().ToArray()) window.Close();
                ThemeManager.Apply(GameShopTheme.Terminal, true);
                SynchronizationContext.SetSynchronizationContext(context);
            }
        });
        try { await operation.Task.WaitAsync(TimeSpan.FromSeconds(timeoutSeconds)); }
        catch (TimeoutException error) when (!operation.Task.IsCompleted)
        {
            _timedOutScenario = name;
            operation.Abort();
            throw new TimeoutException($"WPF scenario {name} did not finish within {timeoutSeconds} seconds.", error);
        }
    }

    public async Task DisposeAsync()
    {
        if (!_ready.Task.IsCompletedSuccessfully) return;
        var dispatcher = await _ready.Task;
        await dispatcher.InvokeAsync(() => Application.Current.Shutdown()).Task.WaitAsync(TimeSpan.FromSeconds(10));
        await _stopped.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    internal static void WaitPastDetailsCloseDelay()
    {
        // Let the popup's 150 ms dispatcher timer run without continuously queuing work.
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    internal static void WithPointerOutsideDetails(FrameworkElement target, Action verify)
    {
        var tip = Assert.IsType<HoverDetails>(HoverDetails.Current);
        Assert.Same(target, tip.PlacementTarget);
        // Raising MouseLeave does not update IsMouseOver. The popup has its own HWND.
        var owner = Window.GetWindow(target);
        var ownerHitTest = owner.IsHitTestVisible;
        var tipHitTest = tip.IsHitTestVisible;
        try
        {
            owner.SetCurrentValue(UIElement.IsHitTestVisibleProperty, false);
            tip.SetCurrentValue(UIElement.IsHitTestVisibleProperty, false);
            target.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.False(target.IsMouseOver);
            Assert.False(tip.IsMouseOver);
            Assert.True(tip.IsOpen);
            verify();
        }
        finally
        {
            tip.SetCurrentValue(UIElement.IsHitTestVisibleProperty, tipHitTest);
            owner.SetCurrentValue(UIElement.IsHitTestVisibleProperty, ownerHitTest);
        }
    }

    internal static void RecordFailure(Exception failure, Window window, FrameworkElement? target, string scenario)
    {
        _failureRecorded = true;
        try
        {
            var dpi = VisualTreeHelper.GetDpi(window);
            var content = window.Content as FrameworkElement ?? window;
            var hasCursor = User32.GetCursorPos(out var cursor);
            var connected = PresentationSource.FromVisual(window) is not null;
            var hit = hasCursor && connected
                ? window.InputHitTest(window.PointFromScreen(new Point(cursor.X, cursor.Y))) as FrameworkElement
                : null;
            var path = Path.Combine(TestOutput.Directory, $"failure-{scenario}");
            File.WriteAllText(path + ".json", JsonSerializer.Serialize(new
            {
                Error = failure.Message, WorkArea = SystemParameters.WorkArea.ToString(),
                Dpi = new { dpi.PixelsPerInchX, dpi.PixelsPerInchY },
                Window = new { window.Left, window.Top, window.ActualWidth, window.ActualHeight, window.IsActive },
                Target = target is null ? null : new { target.Name, Type = target.GetType().Name, Tag = target.Tag as string, target.IsMouseOver },
                Cursor = hasCursor ? new { cursor.X, cursor.Y } : null,
                Hit = hit is null ? null : new { hit.Name, Type = hit.GetType().Name, Tag = hit.Tag as string },
                Focus = Keyboard.FocusedElement is FrameworkElement focused ? $"{focused.GetType().Name}:{focused.Name}" : null
            }, new JsonSerializerOptions { WriteIndented = true }));
            if (!connected || content.ActualWidth <= 0 || content.ActualHeight <= 0) return;
            var drawing = new DrawingVisual();
            var bounds = new Rect(content.RenderSize);
            using (var context = drawing.RenderOpen())
            {
                context.DrawRectangle(window.Background, null, bounds);
                context.DrawRectangle(new VisualBrush(content), null, bounds);
            }
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(bounds.Width * dpi.DpiScaleX),
                (int)Math.Ceiling(bounds.Height * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            bitmap.Render(drawing);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(path + ".png");
            encoder.Save(stream);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or COMException)
        {
            failure.Data["WPF diagnostics"] = error.Message;
            Console.Error.WriteLine(error);
        }
    }

    private static string SanitizeScenarioName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return string.Concat(name.Select(character => invalid.Contains(character) ? '_' : character));
    }
}
