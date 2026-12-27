using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using HongxueCompanion.Core.Data;

namespace HongxueCompanion.App.Windows;

public partial class SidePanelWindow
{
    private WhatsNewStateStore? _whatsNew;
    private bool _hadExistingProfile;
    private WhatsNewWindow? _whatsNewWindow;
    private HighlightPulse? _pulse;
    private int _pulseGeneration;
    private FrameworkElement? _slidingPage;

    internal async Task InitWhatsNew(bool hadExistingProfile)
    {
        _hadExistingProfile = hadExistingProfile;
        await LoadHistoryAsync();
        if (_history is null || UpdateHistory.FindCurrent(_history, AppVersion) is not { } entry) return;
        _whatsNew = await Task.Run(() => WhatsNewStateStore.LoadAsync(_settingsManager, entry, hadExistingProfile));
        RefreshWhatsNewBanner();
    }

    private void RefreshWhatsNewBanner()
    {
        var count = _whatsNew!.Entry.Highlights?.Count(item => !_whatsNew.IsRead(item.Id)) ?? 0;
        WhatsNewBanner.Tag = count > 0;
        WhatsNewText.Text = $"{_whatsNew.Entry.Version} 新版亮点 · {count} 条未读";
    }

    private void OnOpenWhatsNew(object sender, RoutedEventArgs e) => ShowWhatsNew();

    private void ShowWhatsNew()
    {
        if (_whatsNewWindow is { } existing)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }
        var window = new WhatsNewWindow(_whatsNew!) { Owner = this };
        _whatsNewWindow = window;
        window.Closed += (_, _) => _whatsNewWindow = null;
        window.HighlightRead += key =>
        {
            RefreshWhatsNewBanner();
            if (key != null) NavigateToHighlight(key);
        };
        window.HistoryRequested += ShowUpdateHistory;
        window.Show();
    }

    private async void OnDismissWhatsNew(object sender, RoutedEventArgs e)
    {
        var save = _whatsNew!.MarkAllReadAsync();
        _whatsNewWindow?.Close();
        RefreshWhatsNewBanner();
        await save;
    }

    internal void NavigateToHighlight(string key)
    {
        _pulseGeneration++;
        _pulse?.Remove();
        if (key.StartsWith("settings:", StringComparison.Ordinal))
        {
            (int Category, FrameworkElement? Card) route = key switch
            {
                "settings:game" => (0, null),
                "settings:game:auto-recognition" => (0, AutoRecognitionRow),
                "settings:game:passive" => (0, PassiveCaptureRow),
                "settings:game:shop-markers" => (0, ShopMarkers),
                "settings:interface" => (1, null),
                "settings:interface:navigation" => (1, NavigationOptions),
                "settings:keys" => (2, null),
                "settings:about" => (3, null),
                "settings:about:update" => (3, UpdateCard),
                "settings:about:hotdata" => (3, HotDataCard),
                "settings:about:network" => (3, NetworkCard),
                _ => throw new ArgumentOutOfRangeException(nameof(key))
            };
            var opening = !SettingsOpen;
            if (opening) SetSettingsOpen(true);
            SettingsCategoryList.SelectedIndex = route.Category;
            if (route.Card is null) SettingsScroll.ScrollToTop();
            Pulse(route.Card ?? (TabItem)SettingsCategoryList.SelectedItem, SettingsPanel, opening);
            return;
        }

        var tab = key switch
        {
            "tab:codex" => CodexTab,
            "tab:tracking" or "tracking:checklist" or "tracking:map" => TrackingTab,
            "tab:lineups" => LineupsTab,
            "tab:runinfo" => RunInfoTab,
            "tab:history" or "history:matches" => HistoryTab,
            _ => throw new ArgumentOutOfRangeException(nameof(key))
        };
        if (tab.Visibility != Visibility.Visible)
        {
            ShowToast($"「{tab.Header}」已隐藏，可在「设置 → 界面」重新显示。");
            return;
        }

        if (SettingsOpen) SetSettingsOpen(false);
        var switching = !tab.IsSelected;
        MainTabs.SelectedItem = tab;
        FrameworkElement target = tab;
        switch (key)
        {
            case "tracking:checklist":
            case "tracking:map":
                TrackingView.TrackingPageList.SelectedIndex = key == "tracking:checklist" ? 0 : 2;
                target = (ListBoxItem)TrackingView.TrackingPageList.SelectedItem;
                break;
            case "tab:lineups":
                LineupsSegment.SelectedIndex = 0;
                break;
            case "history:matches":
                HistoryView.CloseDetails();
                HistoryView.SectionTabs.SelectedIndex = 1;
                target = (ListBoxItem)HistoryView.SectionTabs.SelectedItem;
                break;
        }
        Pulse(target, (FrameworkElement)tab.Content, switching);
    }

    private async void Pulse(FrameworkElement target, FrameworkElement page, bool switching)
    {
        var generation = _pulseGeneration;
        if (switching || _slidingPage == page || IsMoving())
        {
            _slidingPage = page;
            await Task.Delay(240);
            // A busy dispatcher can start the first animation frame late.
            while (generation == _pulseGeneration && IsVisible && page.IsVisible && IsMoving())
                await Task.Delay(16);
            if (generation != _pulseGeneration) return;
            _slidingPage = null;
        }
        if (!IsVisible || !target.IsVisible || SettingsOpen != (page == SettingsPanel)) return;
        UpdateLayout();
        if (SettingsScroll.IsAncestorOf(target))
        {
            target.BringIntoView(new Rect(0, -6, target.ActualWidth, Math.Min(target.ActualHeight + 12, SettingsScroll.ViewportHeight)));
            SettingsScroll.UpdateLayout();
        }
        if (AdornerLayer.GetAdornerLayer(target) is { } layer)
            _pulse = new HighlightPulse(this, target, layer);

        bool IsMoving() => page.RenderTransform is TranslateTransform move && (move.X != 0 || move.Y != 0);
    }

    private sealed class HighlightPulse : Adorner
    {
        private readonly Border _outline = new() { BorderThickness = new Thickness(2) };
        private readonly Border _glow = new()
        {
            BorderThickness = new Thickness(4), Opacity = 0.45, Effect = new BlurEffect { Radius = 4 }
        };
        private readonly SidePanelWindow _owner;
        private readonly AdornerLayer _layer;

        public HighlightPulse(SidePanelWindow owner, FrameworkElement target, AdornerLayer layer) : base(target)
        {
            _owner = owner;
            _layer = layer;
            IsHitTestVisible = false;
            foreach (var border in new[] { _glow, _outline })
            {
                border.SetResourceReference(Border.BorderBrushProperty, "EliteBrush");
                border.SetResourceReference(Border.CornerRadiusProperty, "RowCornerRadius");
                AddVisualChild(border);
            }
            layer.Add(this);
            owner.Closed += OnClosed;
            target.IsVisibleChanged += OnVisibilityChanged;
            var pulse = new DoubleAnimation(1, 0.4, TimeSpan.FromMilliseconds(500))
            {
                AutoReverse = true, RepeatBehavior = new RepeatBehavior(TimeSpan.FromSeconds(2.5))
            };
            pulse.Completed += (_, _) => Remove();
            BeginAnimation(OpacityProperty, pulse);
        }

        protected override int VisualChildrenCount => 2;
        protected override Visual GetVisualChild(int index) => index == 0 ? _glow : _outline;
        protected override Size ArrangeOverride(Size finalSize)
        {
            _glow.Arrange(new Rect(-5, -5, finalSize.Width + 10, finalSize.Height + 10));
            _outline.Arrange(new Rect(-3, -3, finalSize.Width + 6, finalSize.Height + 6));
            return finalSize;
        }

        private void OnClosed(object? sender, EventArgs e) => Remove();
        private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!AdornedElement.IsVisible) Remove();
        }

        internal void Remove()
        {
            _owner.Closed -= OnClosed;
            AdornedElement.IsVisibleChanged -= OnVisibilityChanged;
            BeginAnimation(OpacityProperty, null);
            _layer.Remove(this);
            _owner._pulse = null;
        }
    }
}
