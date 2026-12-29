using System.Windows;
using System.Windows.Controls;
using HongxueCompanion.App.Windows;

namespace HongxueCompanion.App.Controls;

public partial class VersionChangeBadge : Button
{
    public static readonly DependencyProperty EntryNameProperty = DependencyProperty.Register(
        nameof(EntryName), typeof(string), typeof(VersionChangeBadge),
        new PropertyMetadata(null, (d, _) => ((VersionChangeBadge)d).Refresh()));

    public string? EntryName
    {
        get => (string?)GetValue(EntryNameProperty);
        set => SetValue(EntryNameProperty, value);
    }

    public string Category { get; set; } = "";
    private SidePanelWindow? _panel;

    public VersionChangeBadge()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            _panel = HoverDetails.FindPanel(this);
            if (_panel != null) _panel.VersionsChanged += Refresh;
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            if (_panel != null) _panel.VersionsChanged -= Refresh;
            _panel = null;
        };
    }

    private void Refresh()
    {
        if (_panel == null || EntryName == null || _panel.VersionView.LatestChange(Category, EntryName) is not { } link)
        {
            Visibility = Visibility.Collapsed;
            return;
        }
        var (version, change) = link;
        Tag = change.Change;
        bool selectable = _panel.CodexTab.Visibility == Visibility.Visible &&
            (Category is not ("干员" or "装备") || Window.GetWindow(this) is PinnedDetails);
        Focusable = IsHitTestVisible = selectable;
        Content = $"{version.DisplayName} {change.Change}";
        Visibility = Visibility.Visible;
    }

    private void OnNavigate(object sender, RoutedEventArgs e)
    {
        if (IsHitTestVisible && EntryName is { } name && _panel?.VersionView.LatestChange(Category, name) is { } link)
            _panel.ShowChange(link.Version.Id, Category, name);
    }
}
