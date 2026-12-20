// Modified for ASP Assistant Regulation on 2026-11-09; see NOTICE.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using HongxueCompanion.App.Windows;
using HongxueCompanion.App.Views;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.App.Controls;

public partial class EquipmentCard : UserControl
{
    public static readonly RoutedEvent TrackingToggledEvent =
        EventManager.RegisterRoutedEvent(
            "TrackingToggled", RoutingStrategy.Bubble,
            typeof(RoutedEventHandler), typeof(EquipmentCard));

    public event RoutedEventHandler TrackingToggled
    {
        add => AddHandler(TrackingToggledEvent, value);
        remove => RemoveHandler(TrackingToggledEvent, value);
    }

    public Func<string, bool>? IsTrackedCheck { get; set; }
    public bool IsTracked { get; set; }
    public bool ShowTrackingButton
    {
        get => TrackButton.Visibility == Visibility.Visible;
        set => TrackButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public EquipmentCard()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        // A card created before it joins the list's visual tree cannot find the view's tracking check yet.
        Loaded += (_, _) =>
        {
            RefreshProviders();
            if (IsTrackedCheck is not null) return;
            IsTrackedCheck = FindAncestor<EquipmentBrowseView>()?.IsTrackedCheck;
            if (IsTrackedCheck is not null && DataContext is Equipment eq) RefreshTrackedState(IsTrackedCheck(eq.Name));
        };
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        // Inherit IsTrackedCheck from parent view if not explicitly set
        if (IsTrackedCheck == null)
            IsTrackedCheck = FindAncestor<EquipmentBrowseView>()?.IsTrackedCheck;
        // Recycled cards get a new item: reset the tracked state as well.
        IsTracked = DataContext is Equipment eq && IsTrackedCheck?.Invoke(eq.Name) == true;
        if (DataContext is Equipment eq2)
        {
            LoadIcon(eq2.IconPath);
        }
        UpdateEffectDisplay();
        RefreshProviders();
        UpdateTrackButton();
    }

    private T? FindAncestor<T>() where T : DependencyObject
    {
        DependencyObject? current = VisualTreeHelper.GetParent(this);
        while (current != null)
        {
            if (current is T t) return t;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private void RefreshProviders()
    {
        var target = FindAncestor<HoverDetails>()?.PlacementTarget ?? this;
        var panel = Window.GetWindow(target) as SidePanelWindow ?? Application.Current?.MainWindow as SidePanelWindow;
        if (panel == null || DataContext is not Equipment item || panel.EquipmentProviderIndex[item.Name] is not { Count: > 0 } providers)
        {
            Providers.ItemsSource = null;
            ProviderBar.Visibility = Visibility.Collapsed;
            return;
        }

        Providers.ItemsSource = providers.Select(p => new
        {
            Provider = p,
            IsBanned = panel.IsOperatorUnavailable(p.OperatorName)
        }).ToArray();
        ProviderBar.Visibility = Visibility.Visible;
    }

    private void UpdateEffectDisplay()
    {
        Frame.Visibility = DataContext is Equipment ? Visibility.Visible : Visibility.Collapsed;
        if (DataContext is not Equipment eq) return;

        PricePill.Visibility = eq.Price.HasValue ? Visibility.Visible : Visibility.Collapsed;
        PricePill.Content = $"{eq.Price} 资金";
        var normal = eq.Normal.EffectDescription;
        var elite = eq.Elite.EffectDescription;
        bool compare = elite.Length > 0 && normal != elite;
        NoEliteBadge.Visibility = elite.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        JobChangeBadge.Visibility = eq.JobChangeCovenant.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        DisposableBadge.Visibility = normal.Contains("装备时销毁") || elite.Contains("装备时销毁")
            ? Visibility.Visible : Visibility.Collapsed;
        Legend.Visibility = compare ? Visibility.Visible : Visibility.Collapsed;
        RecipeBar.Visibility = Visibility.Collapsed;
        if (!compare)
        {
            var recipe = TooltipTextFormatter.ExtractRecipe(normal);
            TooltipText.Render(EffectText, recipe.BodyText);
            if (recipe.PartnerName != null)
            {
                Partner.Text = recipe.PartnerName;
                Result.Text = recipe.ResultName;
                RecipeBar.Visibility = Visibility.Visible;
            }
            return;
        }

        EffectText.Inlines.Clear();
        var parts = InlineDiffFormatter.Format(normal, elite) ?? [new($"普通：{normal}\n精锐：{elite}")];
        foreach (var part in parts)
        {
            if (part.IsElite)
            {
                var run = new Run(part.Text) { FontWeight = FontWeights.Bold };
                run.SetResourceReference(TextElement.ForegroundProperty, "EliteBrush");
                EffectText.Inlines.Add(run);
                continue;
            }
            foreach (var segment in TooltipTextFormatter.Split(part.Text))
            {
                var run = new Run(segment.Text);
                if (segment.Highlight == TooltipHighlight.Danger)
                {
                    run.SetResourceReference(TextElement.ForegroundProperty, "DangerBrush");
                    run.FontWeight = FontWeights.Bold;
                }
                EffectText.Inlines.Add(run);
            }
        }
    }

    private void OnTrackClick(object sender, RoutedEventArgs e)
    {
        IsTracked = !IsTracked;
        UpdateTrackButton();
        RaiseEvent(new RoutedEventArgs(TrackingToggledEvent, this));
    }

    /// <summary>Shared icon cache; also clears the icon of a recycled card whose new item has none.</summary>
    private void LoadIcon(string iconPath)
        => IconImage.Source = Converters.LocalPathToImageConverter.LoadCached(iconPath);

    public void RefreshTrackedState(bool isTracked)
    {
        IsTracked = isTracked;
        UpdateTrackButton();
    }

    private void UpdateTrackButton()
    {
        TrackButton.Content = IsTracked ? "★ 追踪中" : "☆ 追踪";
        TrackButton.Tag = IsTracked ? "tracked" : "";
    }
}
