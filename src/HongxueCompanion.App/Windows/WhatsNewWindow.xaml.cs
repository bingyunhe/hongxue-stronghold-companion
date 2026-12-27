using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using CommunityToolkit.Mvvm.ComponentModel;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Interop;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.App.Windows;

public partial class WhatsNewWindow : Window
{
    private readonly WhatsNewStateStore _store;
    internal event Action<string?>? HighlightRead;
    internal event Action? HistoryRequested;

    private sealed class Row(UpdateHighlight item, bool read) : ObservableObject
    {
        private bool _read = read;
        public UpdateHighlight Item { get; } = item;
        public bool Read { get => _read; set => SetProperty(ref _read, value); }
        public bool HasPath => !string.IsNullOrWhiteSpace(Item.PathHint);
        public bool CanNavigate => !string.IsNullOrEmpty(Item.TargetKey);
    }

    public WhatsNewWindow(WhatsNewStateStore store)
    {
        InitializeComponent();
        _store = store;
        VersionBadge.Text = store.Entry.Version;
        HighlightList.ItemsSource = store.Entry.Highlights?.Select(item => new Row(item, store.IsRead(item.Id))).ToArray();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (Owner is null) return;
        var owner = new WindowInteropHelper(Owner).Handle;
        var hwnd = new WindowInteropHelper(this).Handle;
        var side = User32.ReadWindowRect(owner);
        var work = User32.GetMonitorGeometry(side.Left + side.Width / 2, side.Top + side.Height / 2).WorkArea;
        var bounds = User32.ReadWindowRect(hwnd);
        var dpi = User32.GetWindowDpiScale(owner);
        var gap = (int)Math.Round(8 * dpi);
        var left = side.Left - work.Left;
        var right = work.Right - side.Right;
        var space = Math.Max(left, right);
        var width = Math.Min(bounds.Width, Math.Max((int)Math.Ceiling(MinWidth * dpi), space - gap));
        var x = left > right ? side.Left - gap - width : side.Right + gap;
        User32.SetWindowBounds(hwnd, WindowGeometry.ClampBounds(new RECT
        {
            Left = x, Right = x + width, Top = side.Top, Bottom = side.Top + bounds.Height
        }, work));
    }

    private async void OnHighlight(object sender, RoutedEventArgs e)
    {
        var row = (Row)((Button)sender).DataContext;
        row.Read = true;
        var save = _store.MarkReadAsync(row.Item.Id);
        HighlightRead?.Invoke(row.CanNavigate ? row.Item.TargetKey : null);
        await save;
    }

    private async void OnReadAll(object sender, RoutedEventArgs e)
    {
        var save = _store.MarkAllReadAsync();
        HighlightRead?.Invoke(null);
        Close();
        await save;
    }

    private void OnViewHistory(object sender, RoutedEventArgs e)
    {
        Close();
        HistoryRequested?.Invoke();
    }

    private void OnTitleBarDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
}
