using System.Windows;
using System.Windows.Controls;
using HongxueCompanion.Core.Models;

namespace HongxueCompanion.App.Views;

public partial class ShopMarkerSettingsCard : UserControl
{
    private ShopMarkerSettings _settings = new();
    internal ShopMarkerSettings Settings => _settings;
    private bool _initializing;
    internal event Action<ShopMarkerSettings>? Changed;

    public ShopMarkerSettingsCard() => InitializeComponent();

    internal void Initialize(ShopMarkerSettings settings)
    {
        _initializing = true;
        settings.Normalize();
        _settings = settings;
        Mode.SelectedIndex = (int)settings.Mode;
        Position.SelectedIndex = (int)settings.Position;
        _initializing = false;
        Rebuild();
        Preview();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        _settings.Mode = (ShopMarkerMode)Mode.SelectedIndex;
        _settings.Position = (ShopMarkerAnchor)Position.SelectedIndex;
        if (sender == Mode) Rebuild();
        Apply();
    }

    private void OnReset(object sender, RoutedEventArgs e)
    {
        Initialize(new());
        Changed?.Invoke(_settings);
    }

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        _settings.Rules.Add(new() { Stage = "前期", Color = "#2365C4", Label = "前期", Icon = ShopMarkerIcon.Star });
        Rebuild();
        Apply();
        ((ShopMarkerRow)Rows.Children[_settings.Rules.Count - 1]).BringIntoView();
    }

    private void Rebuild()
    {
        Rows.Children.Clear();
        var rules = _settings.Rules;
        Count.Text = $"自定义种类  {rules.Count}/{ShopMarkerSettings.MaxRules}";
        AddRule.IsEnabled = rules.Count < ShopMarkerSettings.MaxRules;
        foreach (var rule in rules)
        {
            var index = Rows.Children.Count;
            var row = new ShopMarkerRow(_settings, rule, $"种类 {index + 1}", () => Apply(rule));
            row.Up.IsEnabled = index > 0;
            row.Down.IsEnabled = index < rules.Count - 1;
            row.Up.Click += (_, _) => Move(index - 1);
            row.Down.Click += (_, _) => Move(index + 1);
            row.Delete.Click += (_, _) => { rules.RemoveAt(index); Rebuild(); Apply(); };
            Rows.Children.Add(row);

            void Move(int to)
            {
                (rules[index], rules[to]) = (rules[to], rules[index]);
                Rebuild();
                Apply(rule);
                ((ShopMarkerRow)Rows.Children[to]).BringIntoView();
            }
        }
        Rows.Children.Add(new ShopMarkerRow(_settings, _settings.Main, "主追踪（成型/默认）", () => Apply()));
        Rows.Children.Add(new ShopMarkerRow(_settings, _settings.Transition, "过渡干员", () => Apply()));
    }

    private void Apply(ShopMarkerRule? edited = null)
    {
        _settings.Normalize();
        Preview(edited);
        Changed?.Invoke(_settings);
    }

    private void Preview(ShopMarkerRule? edited = null)
    {
        var stage = edited is { BindTarget: ShopMarkerTarget.Stage, Stage.Length: > 0 } && edited.Stage != "成型"
            ? edited.Stage : _settings.Rules.FirstOrDefault(r => r.BindTarget == ShopMarkerTarget.Stage &&
                r.Stage.Length > 0 && r.Stage != "成型")?.Stage ?? "前期";
        var equipment = edited is { BindTarget: not ShopMarkerTarget.Stage }
            ? edited : _settings.Rules.FirstOrDefault(r => r.BindTarget != ShopMarkerTarget.Stage);
        Show(MainSample, new() { IsManual = false });
        Show(TransitionSample, new() { Role = TrackingRole.Transition, Stages = stage });
        Show(EquipmentSample, new() { Type = TrackingType.Equipment,
            EquipmentKind = equipment?.BindTarget == ShopMarkerTarget.AlternativeEquipment
                ? TrackedEquipmentKind.Candidate : TrackedEquipmentKind.Planned });

        void Show(Grid cell, TrackingEntry entry)
        {
            cell.Children.Clear();
            var marker = _settings.Resolve([entry], entry.IsTransition);
            if (!marker.Visible) return;
            cell.Children.Add(new Viewbox
            {
                Child = new ShopMarkerBadge(marker), MaxHeight = 21,
                VerticalAlignment = _settings.Position == ShopMarkerAnchor.NameTop ? VerticalAlignment.Bottom : VerticalAlignment.Top,
                HorizontalAlignment = _settings.Position switch
                {
                    ShopMarkerAnchor.CardTopCenter => HorizontalAlignment.Center,
                    ShopMarkerAnchor.CardTopLeft => HorizontalAlignment.Left,
                    _ => HorizontalAlignment.Right
                }
            });
        }
    }
}
