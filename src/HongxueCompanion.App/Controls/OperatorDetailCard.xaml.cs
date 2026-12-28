using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using HongxueCompanion.App.Converters;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Interop;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.App.Controls;

internal sealed record OperatorHoverContext(Operator Operator, string? SkillId, string? ModuleId,
    string? ModuleName, IReadOnlyList<LoadoutIcon> Equipment, bool IsGuide)
{
    internal static string? ModuleDisplayName(string id, string? name, string? catalogueName = null)
    {
        if (!string.IsNullOrWhiteSpace(name) && name != id) return name;
        if (!string.IsNullOrWhiteSpace(catalogueName) && catalogueName != id) return catalogueName;
        return id.StartsWith("uniequip_001_", StringComparison.Ordinal) ? "初始模组" : name;
    }
}

public partial class OperatorDetailCard : UserControl
{
    private Operator CurrentOperator => (DataContext as OperatorHoverContext)?.Operator ?? (Operator)DataContext;
    private IReadOnlyList<OperatorSkillOption> _skills = [];
    private LoadoutIconIndex? _icons;
    private readonly Func<string, Button, Task>? _saveDefault;
    private readonly List<Ellipse> _markers = [];
    private int _defaultIndex;
    private bool _saving;
    public bool IsPinned { get; }
    public bool ShowPinHint
    {
        get => !IsPinned && HintRow.Visibility == Visibility.Visible;
        set => PinActions.Visibility = HintRow.Visibility = Visible(IsPinned || value);
    }

    public OperatorDetailCard() : this(false)
    {
        DataContextChanged += (_, _) => RefreshHover();
        // A shared ToolTip may reopen on the same operator after its default skill changed.
        Loaded += (_, _) => RefreshHover();
    }

    private OperatorDetailCard(bool isPinned)
    {
        InitializeComponent();
        IsPinned = isPinned;
        ShowPinHint = false;
        Width = isPinned ? 312 : 288;
        MaxHeight = 580;
        CloseButton.Visibility = Mode.Visibility = Tabs.Visibility = Visible(isPinned);
        Legend.Visibility = Visible(!isPinned);
        if (isPinned)
        {
            Frame.SetResourceReference(Border.BorderBrushProperty, "EliteBrush");
            PinBadge.Tag = "Pinned";
            PinnedLabel.Text = "已固定";
            Hint.Text = "已固定 · 再次单击或按 Esc 关闭";
        }
        Mode.SelectedIndex = 0;
        Tabs.SelectedIndex = 1;
        SkillPicker.Visibility = SetDefault.Visibility = Visibility.Collapsed;
    }

    private void RefreshHover()
    {
        var context = DataContext as OperatorHoverContext;
        var op = context?.Operator ?? DataContext as Operator;
        // Keep normal template inheritance intact, including during off-screen measurement.
        if (context == null) Frame.ClearValue(DataContextProperty);
        else Frame.DataContext = op;
        Frame.Visibility = Visible(op != null);
        if (op == null) return;

        // The popup has its own visual tree. Resolve the owning panel through the hover target.
        DependencyObject? parent = VisualTreeHelper.GetParent(this);
        while (parent != null && parent is not (System.Windows.Controls.ToolTip or HoverDetails)) parent = VisualTreeHelper.GetParent(parent);
        var target = (parent as ToolTip)?.PlacementTarget ?? (parent as HoverDetails)?.PlacementTarget;
        var panel = (target == null ? null : Window.GetWindow(target) as SidePanelWindow)
                    ?? Application.Current.MainWindow as SidePanelWindow;
        if (target != null && PresentationSource.FromVisual(target) != null)
            FitToTarget(target, WindowUiScale.SourceScale(target));
        BindOperator(op, panel?.LoadoutIcons, panel?.DefaultOperatorSkill(op.Name));
        SkillBadge.Visibility = Visibility.Collapsed;
        if (!string.IsNullOrEmpty(context?.SkillId))
        {
            for (int i = 0; i < _skills.Count; i++)
            {
                if (_skills[i].Id != context.SkillId) continue;
                _defaultIndex = i;
                SkillBadgeText.Text = context.IsGuide ? "攻略携带" : "本局携带";
                SkillBadge.Visibility = Visibility.Visible;
                break;
            }
        }
        RenderComparison();
        if (!string.IsNullOrEmpty(context?.ModuleId)) RenderCarriedModule(context, context.ModuleId);
        EquipmentList.ItemsSource = context?.Equipment;
        EquipmentSection.Visibility = Visible(EquipmentList.Items.Count > 0);
        EquipmentLabel.Text = $"携带装备（{EquipmentList.Items.Count}）";
    }

    private void BindOperator(Operator op, LoadoutIconIndex? icons, string? defaultId)
    {
        _icons = icons;
        TraitBand.Visibility = Visible(op.Normal.Traits.Count > 0);
        PricePill.Visibility = Visible(op.RecruitmentPrice.HasValue);
        ClassLine.Text = op.Profile is { } profile
            ? $"{profile.Profession} · {profile.SubProfession} · {profile.Position} · 阻挡 {profile.BlockCount}" : "";
        RoleLine.Visibility = Visible(!string.IsNullOrEmpty(op.Profile?.RoleText));
        _defaultIndex = 0;
        _skills = op.IsCustom ? op.SkillOptions : op.Details?.Skills ?? [];
        for (int i = 0; i < _skills.Count; i++)
        {
            if (_skills[i].Id == op.Details?.SkillId) _defaultIndex = i;
            if (_skills[i].Id != defaultId) continue;
            _defaultIndex = i;
            break;
        }
    }

    internal OperatorDetailCard(Operator op, bool isPinned, LoadoutIconIndex? icons, string? defaultId,
        Func<string, Button, Task>? saveDefault) : this(isPinned)
    {
        DataContext = op;
        _saveDefault = saveDefault;
        BindOperator(op, icons, defaultId);
        bool multiple = isPinned && _skills.Count > 1;
        SkillPicker.Visibility = SetDefault.Visibility = Visible(multiple);
        if (multiple)
        {
            for (int i = 0; i < _skills.Count; i++)
            {
                var option = _skills[i];
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(new Image { Source = Icon(option.Id), Width = 22, Height = 22 });
                row.Children.Add(new TextBlock { Text = "一二三"[i] + "技能", Margin = new Thickness(4, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center });
                var dot = new Ellipse { Width = 5, Height = 5, Margin = new Thickness(4, 0, 0, 0) };
                dot.SetResourceReference(Shape.FillProperty, "EliteBrush");
                row.Children.Add(dot);
                _markers.Add(dot);
                var item = new ListBoxItem { Content = row };
                System.Windows.Automation.AutomationProperties.SetName(item, option.Normal.Name);
                SkillPicker.Items.Add(item);
            }
            SkillPicker.SelectedIndex = _defaultIndex;
            BindSelection(SkillPicker, RenderSkill);
        }
        if (isPinned && op.Details is { Modules.Count: > 1 } details)
        {
            foreach (var module in details.Modules)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                if (ModuleImage(module.Id) is { } image)
                    row.Children.Add(new Image { Source = image, Width = 22, Height = 22, Margin = new Thickness(0, 0, 4, 0) });
                row.Children.Add(new TextBlock { Text = module.TypeName, VerticalAlignment = VerticalAlignment.Center });
                ModulePicker.Items.Add(new ListBoxItem { Content = row });
            }
            ModulePicker.SelectedIndex = 0;
            ModulePicker.Visibility = Visibility.Visible;
            BindSelection(ModulePicker, RenderModule);
        }
        BindSelection(Mode, RenderComparison);
        BindSelection(Tabs, RenderPage);
        RenderComparison();
    }

    internal void FitToTarget(UIElement target, double scale)
    {
        var origin = target.PointToScreen(new Point());
        var work = User32.GetMonitorGeometry((int)origin.X, (int)origin.Y).WorkArea;
        FitToWorkArea(new Size(work.Width, work.Height), VisualTreeHelper.GetDpi(target), scale);
    }

    internal void FitToWorkArea(Size work, DpiScale dpi, double scale)
    {
        MaxWidth = Math.Min(Width, work.Width / dpi.DpiScaleX / scale * 0.85);
        MaxHeight = Math.Min(580, work.Height / dpi.DpiScaleY / scale * 0.85);
    }

    private static void BindSelection(ListBox picker, Action render)
    {
        picker.SelectionChanged += (_, e) =>
        {
            // Ctrl-click must not leave a tab or module without a selection.
            if (picker.SelectedIndex < 0) picker.SelectedItem = e.RemovedItems[0];
            else render();
        };
    }

    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private ImageSource? Icon(string? id) => id is null ? null :
        LocalPathToImageConverter.LoadCached(_icons?.Skills.GetValueOrDefault(id)?.IconPath);

    private void RenderComparison()
    {
        TraitSections.Children.Clear();
        var op = CurrentOperator;
        for (int i = 0; i < op.Normal.Traits.Count; i++)
        {
            var trait = op.Normal.Traits[i];
            var heading = new TextBlock { Text = trait.TraitType, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
            heading.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            TraitSections.Children.Add(heading);
            AddComparison(TraitSections, trait.TraitDescription, op.Elite.Traits[i].TraitDescription);
        }
        RenderPage();
    }

    private void RenderPage()
    {
        BodyScroll.ScrollToTop();
        TextSections.Children.Clear();
        int page = Tabs.SelectedIndex;
        SkillSection.Visibility = Visible(page == 1);
        ModuleSection.Visibility = Visible(page == 2 && CurrentOperator.Details is { Modules.Count: > 0 });
        if (page == 0)
        {
            if (CurrentOperator.Details is { Talents.Count: > 0 } details)
                foreach (var talent in details.Talents) AddSection(talent.Name, talent.Normal, talent.Elite);
            else AddSection("暂无天赋");
        }
        if (page == 1) RenderSkill();
        if (page == 2)
        {
            if (CurrentOperator.Details is { Modules.Count: > 0 }) RenderModule();
            else AddSection("暂无模组");
        }
    }

    private void AddSection(string title, string? normal = null, string? elite = null)
    {
        TextSections.Children.Add(new TextBlock { Text = title, Style = (Style)FindResource("DetailHeading"),
            Margin = new Thickness(0, 8, 0, 4) });
        if (normal is null) return;
        AddComparison(TextSections, normal, elite ?? normal);
    }

    private void AddComparison(StackPanel panel, string normal, string elite, TextBlock? skillText = null)
    {
        var text = skillText ?? new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 19 };
        text.Inlines.Clear();
        if (Mode.SelectedIndex != 0 || normal == elite)
        {
            var description = Mode.SelectedIndex == 2 ? elite : normal;
            if (skillText != null) text.Text = description;
            else TooltipText.AppendWithBadges(text, description, comparing: false);
            panel.Children.Add(text);
            return;
        }

        var comparison = InlineDiffFormatter.FormatRich(normal, elite);
        if (comparison == null)
        {
            AddRow(normal, false);
            AddRow(elite, true);
            return;
        }
        if (comparison.Addition != null)
        {
            panel.Children.Add(new ContentPresenter
            {
                Content = comparison, ContentTemplate = (DataTemplate)FindResource("EliteAddition")
            });
            if (comparison.IsUnlock) return;
        }
        foreach (var part in comparison.Body)
        {
            if (part.IsElite) AppendElite(text, part.Text);
            else TooltipText.AppendWithBadges(text, part.Text, comparing: true);
        }
        panel.Children.Add(text);

        void AddRow(string description, bool isElite)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
            row.Children.Add(new Border
            {
                Style = (Style)FindResource("ComparisonLabel"), Tag = isElite ? "Elite" : null,
                Child = new TextBlock { Text = isElite ? "精锐" : "普通", FontWeight = FontWeights.Bold, FontSize = 9.5, LineHeight = 15 }
            });
            var body = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 11.5, LineHeight = 19 };
            TooltipText.AppendWithBadges(body, description, comparing: false);
            row.Children.Add(body);
            panel.Children.Add(row);
        }
    }

    private ImageSource? ModuleImage(string id) =>
        LocalPathToImageConverter.LoadCached(_icons?.Modules.GetValueOrDefault(id)?.IconPath);

    private void RenderCarriedModule(OperatorHoverContext context, string id)
    {
        var module = context.Operator.Details?.Modules.Find(m => m.Id == id);
        var name = OperatorHoverContext.ModuleDisplayName(id, module?.Name ?? context.ModuleName,
            _icons?.Modules.GetValueOrDefault(id)?.Name);
        if (string.IsNullOrWhiteSpace(name)) return;
        ModuleSection.Style = (Style)FindResource("LoadoutBox");
        ModuleSection.Visibility = ModuleBadge.Visibility = Visibility.Visible;
        ModuleBadgeText.Text = context.IsGuide ? "攻略模组" : "本局模组";
        ModuleCode.Text = module?.TypeName ?? "";
        ModuleName.Text = name;
        ModuleIcon.Source = ModuleImage(id);
        ModuleText.Visibility = Visible(module != null);
        if (module != null) RenderModuleEffect(module);
    }

    private void RenderModule()
    {
        var op = CurrentOperator;
        var module = op.Details!.Modules[ModulePicker.Items.Count == 0 ? 0 : ModulePicker.SelectedIndex];
        ModuleIcon.Source = ModulePicker.Items.Count == 0 ? ModuleImage(module.Id) : null;
        ModuleSection.Padding = new Thickness(0, 8, 0, 0);
        ModuleName.Text = $"{module.Name} · {module.TypeName}" + (op.IsTierPending ? "（按Ⅴ阶参考）" : "");
        RenderModuleEffect(module);
    }

    private void RenderModuleEffect(OperatorModule module)
    {
        var elite = module.EliteByTier?[CurrentOperator.Tier] ?? module.Elite;
        if (!IsPinned && module.Normal == "未装备模组") ModuleText.Text = elite;
        else Compare(ModuleText, module.Normal, elite);
    }

    private void RenderSkill()
    {
        int index = SkillPicker.SelectedIndex >= 0 ? SkillPicker.SelectedIndex : _defaultIndex;
        var option = _skills.Count > 0 ? _skills[index] : null;
        var normal = option?.Normal ?? CurrentOperator.Normal.Skill;
        var elite = option?.Elite ?? CurrentOperator.Elite.Skill ?? normal;
        if (normal is null || elite is null)
        {
            SkillSection.Visibility = Visibility.Collapsed;
            AddSection("暂无技能");
            return;
        }
        SkillName.Text = normal.Name;
        SkillIcon.Source = _markers.Count == 0 ? Icon(option?.Id ?? CurrentOperator.Details?.SkillId) : null;
        SkillIcon.Visibility = Visible(SkillIcon.Source is not null);
        Compare(SkillCost, normal.CostText, elite.CostText);
        SkillDescription.Children.Clear();
        AddComparison(SkillDescription, normal.Description, elite.Description, SkillText);
        for (int i = 0; i < _markers.Count; i++)
            _markers[i].Visibility = i == _defaultIndex ? Visibility.Visible : Visibility.Hidden;
        SetDefault.Content = index == _defaultIndex ? "✓ 已默认" : "设为默认";
        SetDefault.IsEnabled = !_saving && index != _defaultIndex && _saveDefault is not null;
    }

    private async void OnSetDefault(object sender, RoutedEventArgs e)
    {
        int index = SkillPicker.SelectedIndex;
        _saving = true;
        SetDefault.IsEnabled = false;
        try
        {
            await _saveDefault!(_skills[index].Id, SetDefault);
            _defaultIndex = index;
        }
        finally
        {
            _saving = false;
            RenderSkill();
        }
    }

    private void Compare(TextBlock text, string normal, string elite)
    {
        text.Inlines.Clear();
        if (Mode.SelectedIndex != 0)
        {
            text.Text = Mode.SelectedIndex == 1 ? normal : elite;
            return;
        }
        var parts = InlineDiffFormatter.Format(normal, elite);
        if (parts is null)
        {
            text.Text = $"普通：{normal}\n精锐：{elite}";
            return;
        }
        foreach (var part in parts)
        {
            if (part.IsElite) AppendElite(text, part.Text);
            else text.Inlines.Add(new Run(part.Text));
        }
    }

    private static void AppendElite(TextBlock text, string value)
    {
        var run = new Run(value) { FontWeight = FontWeights.Bold };
        run.SetResourceReference(TextElement.ForegroundProperty, "EliteBrush");
        text.Inlines.Add(run);
    }
}
