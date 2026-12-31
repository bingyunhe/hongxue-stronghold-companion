using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using HongxueCompanion.App.Controls;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.App.Views;

public partial class DeployView
{
    private OcrScannerService? _liveScanner;
    private LiveRoster _roster = new(null, null, []);
    private LiveRoster? _recommendationRoster;
    private LiveRoster DisplayRoster => _recommendationRoster ?? _roster;
    private bool _reviewSlot;
    private bool _readingField;
    private bool ShowingLive => ModeList.SelectedIndex == 0;
    private GarrisonMap? DisplayMap => ShowingLive && _roster.Map is string id && _board?.Find(id) is { } map
        ? BossMapFor(map) : CurrentMap;
    private IReadOnlyList<LiveUnit> VisibleUnits => _roster.Map == DisplayMap?.Id ? _roster.Units : [];

    public void ConnectLiveField(OcrScannerService scanner)
    {
        _liveScanner = scanner;
        if (_state.ManualMap is { } id) scanner.SetManualMap(_board?.Find(id));
        scanner.SetReviewExclusions(PersonalScannerExclusions(), _runExcluded);
        scanner.AutomaticLiveField = false;
        long appliedSequence = 0;
        scanner.FieldOwnershipChanged += evidence =>
        {
            void Apply()
            {
                if (evidence.Sequence <= appliedSequence || !scanner.IsCurrentOwnership(evidence.Frame)) return;
                appliedSequence = evidence.Sequence;
                bool frozen = !evidence.Frame.Passive && evidence.Sold is null && !ShowingLive && IsVisible && _shownPage == Page.Main && _plan != null;
                var previous = frozen ? Candidates() : null;
                if (!_ownership.Observe(evidence)) return;
                if (evidence.Frame.Passive || evidence.Sold is not null) _frozenCandidates = null;
                if (evidence.Frame.Passive) _planCts?.Cancel();
                SaveState();
                RefreshOwnership(previous);
            }
            if (Dispatcher.CheckAccess()) Apply(); else Dispatcher.InvokeAsync(Apply);
        };
        scanner.LiveFieldChanged += () => Dispatcher.InvokeAsync(() => ShowLiveRoster(scanner.LiveRoster));
    }

    internal void ShowLiveRoster(LiveRoster roster, bool explicitRead = false)
    {
        // A manual capture can complete while the automatic board scanner is off.
        if (explicitRead && roster.Observations.LastOrDefault() is { Side: { } side, ManualPreparation: { } hud } frame &&
            IsBossRound(hud.Mode, frame.Round))
        {
            if (_recognizedBossMap != frame.Map || _recognizedBossSide != side)
            {
                _recognizedBossMap = frame.Map;
                _recognizedBossSide = side;
                _routeMap = null;
                _lastPos.Clear();
            }
            SetRoundRouteContext(hud, _liveScanner?.CurrentRoundEnemies ?? _routeEnemies);
        }
        if (explicitRead && _state.ManualMap is { } manual && roster.Map is { } map && map != manual)
        {
            _state.ManualMap = null;
            _liveScanner?.SetManualMap(null);
            _pickingMap = false;
            if (_recognized?.Map.Id != map) _recognized = null;
            _lastSeen = _board?.Find(map);
            _roster = roster;
            _recommendationRoster = null;
            SaveState();
            OnMapChanged();
            return;
        }
        bool passive = roster.Observations.LastOrDefault()?.Passive == true;
        bool leavingPassive = !passive && _recommendationRoster?.Observations.LastOrDefault()?.Passive == true;
        if (_recommendationRoster is not null && !passive && !explicitRead && !leavingPassive)
        {
            _roster = roster;
            RefreshOperatorSync();
            return;
        }
        var previousMap = CurrentMap?.Id;
        var previous = _ready && !ShowingLive ? Candidates() : null;
        var previousLive = previous != null && CurrentMap is { } mapBefore
            ? PlacementPlanRequest.ReadLive(mapBefore, DisplayRoster, _routeRound, previous.Select(c => c.Key).ToHashSet()) : null;
        _roster = roster;
        if (passive) _frozenCandidates = null;
        if (_ready && !ShowingLive && (passive || explicitRead || leavingPassive || IsVisible && roster.Units.Count > 0))
            _recommendationRoster = roster;
        if (previous is not null && (previousMap != CurrentMap?.Id || !previous.SequenceEqual(Candidates())))
        {
            _planCts?.Cancel();
            ScheduleReplan();
        }
        else if (previousLive != null && CurrentMap is { } current)
        {
            var live = Request(current).Options.Live;
            if (live.Count != previousLive.Count || live.Any(p => !previousLive.TryGetValue(p.Key, out var old) || p.Value != old))
            {
                if (MinimizeMoves.IsChecked == true || _planCts != null || _plan == null ||
                    !_recommendedPool.SequenceEqual(Candidates()))
                {
                    RefreshPlacementSummary();
                    ScheduleReplan();
                }
                else Reevaluate();
            }
        }
        if (_ready && ShowingLive && _shownPage == Page.Main)
        {
            if (!_readingField && !_reviewSlot && _pendingBoard == null) LiveMessage.Text = "";
            RefreshAll();
        }
        else if (_ready) RefreshOperatorSync();
    }

    private bool CanSyncOperators => _roster.Observations.LastOrDefault() is { PersonalBoard: true } last
        && VisibleUnits.Count > 0 && (ShowingLive ||
            last.UncertainSlots.Length == 0 && VisibleUnits.All(u => u.Name != null && !u.NeedsReview));

    private void RefreshOperatorSync()
    {
        bool show = CanSyncOperators && _ownership.HasFieldDifference(VisibleUnits);
        SyncOperatorStatusButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        BenchCard.Visibility = ShowingLive || _selected is null || show ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetLiveSummary()
    {
        var last = _roster.Observations.LastOrDefault();
        SyncReadFieldButton.Visibility = last is { PersonalBoard: false, Spectating: false } && VisibleUnits.Count > 0
            ? Visibility.Visible : Visibility.Collapsed;
        LastFieldRead.Visibility = last is null ? Visibility.Collapsed : Visibility.Visible;
        LastFieldRead.Text = last is null ? "" : $"上次识别：第 {last.Round} 回合 {last.Frame.Time:HH:mm}";
        PoolSummary.Text = $"整备区 · {VisibleUnits.Count(u => u.Mark.Slot.Bench)} 人";
        PoolMeta.Text = $"上场 {VisibleUnits.Count(u => !u.Mark.Slot.Bench)}";
        int pending = VisibleUnits.Count(u => u.Name == null || u.NeedsReview);
        if (pending > 0) PoolMeta.Text += $" · 待复核 {pending}";
        if (_roster.Map == DisplayMap?.Id && _roster.Bought.Count > 0)
            PoolMeta.Text += " · 本回合购入 " + string.Join("、", _roster.Bought);
        PoolMeta.ToolTip = PoolMeta.Text;
    }

    private void RefreshLiveRows()
    {
        if (_roster.Map != DisplayMap?.Id && !_readingField) LiveMessage.Text = "点击「识别阵容」读取当前棋盘";
        LiveMessage.Visibility = string.IsNullOrEmpty(LiveMessage.Text) ? Visibility.Collapsed : Visibility.Visible;
        StatusText.Visibility = DetailCard.Visibility = Visibility.Collapsed;
        BenchCard.Visibility = BenchRow.Visibility = Visibility.Visible;
        BenchRow.Columns = 10;
        BenchRow.Children.Clear();
        for (int col = 0; col < 10; col++)
        {
            var slot = new FieldSlot(col,-1);
            var tile = LiveTile(VisibleUnits.FirstOrDefault(u => u.Mark.Slot == slot));
            if (tile.Child == null && _roster.Map == DisplayMap?.Id &&
                _roster.Observations.LastOrDefault()?.UncertainSlots.Contains(slot) == true)
            {
                tile.Child = Text("…", 13, "TextPrimaryBrush", bold: true, center: true);
                tile.ToolTip = $"{slot} · 占用待确认";
            }
            if (tile.ContextMenu == null)
            {
                tile.ContextMenu = new ContextMenu();
                AddMissingUnitItem(tile.ContextMenu, slot);
                AddFeedbackItem(tile.ContextMenu,slot);
                tile.MouseLeftButtonUp += (_, e) => { e.Handled = true; OpenSlot(slot); };
            }
            BenchRow.Children.Add(tile);
        }
        var known = VisibleUnits.Where(u => u.Name != null && _operators.ContainsKey(u.Name)).ToList();
        var positions = new Dictionary<string, (BoardCell Cell, Facing Facing)>();
        var pool = new List<PlacementCandidate>();
        foreach (var unit in known)
        {
            var name = unit.Name!;
            var candidate = new PlacementCandidate(name, unit.Passive ? unit.IsElite : _state.IsElite(name), pool.Count(p => p.Name == name));
            pool.Add(candidate);
            if (!unit.Mark.Slot.Bench) positions[candidate.Key] = (new(unit.Mark.Slot.Col,unit.Mark.Slot.Row),Facing.Right);
        }
        ChecksRow.Children.Clear();
        ChecksBorder.Visibility = Visibility.Visible;
        if (VisibleUnits.Any(u => u.Name == null))
            ChecksRow.Children.Add(Text("有待复核干员，阻挡与治疗待确认",10,"TextSecondaryBrush"));
        else if (positions.Count != 0 && DisplayMap != null && _planner != null)
        {
            var assessment = _planner.Evaluate(DisplayMap,pool,positions,new PlacementOptions { FieldCount = positions.Count });
            foreach (var check in assessment.Checks.Where(c => c.Text.Contains("阻挡") || c.Text.Contains("没人拦") || c.Text.Contains("没有奶")))
                ChecksRow.Children.Add(Text((check.Ok ? "✓ " : "× ") + check.Text,10,check.Ok ? "TextSecondaryBrush" : "DangerBrush",margin:new Thickness(2,0,5,0)));
        }
        OperatorGrid.Children.Clear();
        PlanPanel.Visibility = Visibility.Visible;
        foreach (var member in _roster.Unlocated)
        {
            var label=Text($"待定位 · {member.Name}（上次 {member.LastSlot}）",10,"TextSecondaryBrush",margin:new Thickness(2,0,5,0));
            label.ToolTip="本局曾确认，当前位置待核实。右键可移除已出售的干员。";
            label.ContextMenu=new ContextMenu();
            var displayed = _roster;
            AddSaleItem(label.ContextMenu, member.Name, () => _liveScanner?.ForgetLiveMember(member.Id, displayed) == true);
            ChecksRow.Children.Add(label);
        }
        foreach (var unit in VisibleUnits.Where(u => !u.Mark.Slot.Bench || u.Suggestion!=null))
        {
            var name = unit.Name ?? "待复核";
            var op = unit.Name == null ? null : _operators.GetValueOrDefault(unit.Name);
            var content = new DockPanel();
            content.Children.Add(new Avatar { Text = unit.Name ?? "?", Source = op?.IconPath, Width = AvatarSizes.Sm, Height = AvatarSizes.Sm, Small = true });
            var location = Text(unit.Mark.Slot.ToString(), 10, "TextSecondaryBrush", margin: new Thickness(3,0,0,0));
            DockPanel.SetDock(location,Dock.Right);
            content.Children.Add(location);
            var body = new StackPanel { Margin = new Thickness(5,0,0,0) };
            if (unit.Suggestion is {} hint && CanReviewOperator(hint.Name))
            {
                var confirm=new Button { Content=$"确认{hint.Name}", HorizontalAlignment=HorizontalAlignment.Left,
                    Padding=new Thickness(4,0,4,0), FontSize=11, ToolTip=$"将本格确认为{hint.Name}，上次位于 {hint.LastSlot}" };
                confirm.SetResourceReference(StyleProperty,"SmallActionButton");
                var observed = _roster.Observations.LastOrDefault();
                confirm.Click+=async (_,e)=>{ e.Handled=true; await ConfirmSuggestion(unit, observed, [hint.Name]); };
                body.Children.Add(confirm);
                body.Children.Add(Text($"上次 {hint.LastSlot}",10,"TextSecondaryBrush"));
            }
            else body.Children.Add(Text(unit.IsElite ? name + " · 精锐" : name,11,"TextPrimaryBrush",bold:true));
            if (op != null)
            {
                var covenants = Text("", 9.5, "TextSecondaryBrush");
                Controls.PanelToolTip.AppendNames(covenants, op.CoreCovenants, " · ");
                body.Children.Add(covenants);
            }
            content.Children.Add(body);
            var card = new Border { Child=content, Padding=new Thickness(5,3,5,3), Margin=new Thickness(0,1,4,2),
                CornerRadius=new CornerRadius(4), BorderThickness=new Thickness(1), ContextMenu=LiveMenu(unit), ToolTip=unit.IdentitySource };
            card.SetResourceReference(Border.BackgroundProperty,"CardBackgroundBrush");
            card.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
            card.MouseLeftButtonUp += async (_,_) => { if (_reviewSlot) { _reviewSlot=false; await ReadField(unit); } else OpenSlot(unit.Mark.Slot); };
            OperatorGrid.Children.Add(card);
        }
    }

    private Border LiveTile(LiveUnit? unit)
    {
        var tile = new Border { Width = S-2, Height = S-2, CornerRadius = new(4), Margin=new Thickness(0,0,1,0) };
        tile.SetResourceReference(Border.BackgroundProperty, unit != null && unit.Name == null ? "WarningTintBrush" : "SectionBackgroundBrush");
        if (unit == null) return tile;
        tile.Child = unit.Name is string name ? new Avatar {Text=name, Source=_operators.GetValueOrDefault(name)?.IconPath, Small=true}
            : Text("?",13,"TextPrimaryBrush",bold:true,center:true);
        tile.ToolTip = unit.Name == null ? $"{unit.Mark.Slot} · 身份待确认 · 右键复核或更换"
            : $"{unit.Mark.Slot} · {unit.Name}{(unit.IsElite ? " · 精锐" : "")} · {unit.IdentitySource}\n右键复核或更换";
        tile.ContextMenu = LiveMenu(unit);
        tile.Cursor = Cursors.Hand;
        tile.MouseLeftButtonUp += async (_,e) => { e.Handled=true; if (_reviewSlot) { _reviewSlot=false; await ReadField(unit); }
            else OpenSlot(unit.Mark.Slot); };
        return tile;
    }

    private ContextMenu LiveMenu(LiveUnit unit)
    {
        var menu = new ContextMenu();
        var observed = _liveScanner?.LiveRoster.Observations.LastOrDefault(o =>
            o.Units.Any(u => ReferenceEquals(u.Mark, unit.Mark)));
        var displayed = new List<string>();
        if (unit.Suggestion is {} hint && CanReviewOperator(hint.Name))
        {
            var accept=new MenuItem { Header=$"确认{hint.Name}（上次 {hint.LastSlot}）" };
            displayed.Add(hint.Name);
            accept.Click+=async (_,_)=>await ConfirmSuggestion(unit, observed, displayed.ToArray());
            menu.Items.Add(accept);
        }
        var review = new MenuItem {Header="复核此格"};
        if (unit.Name==null)
        {
            var quick=new List<MenuItem>();
            menu.Opened+=async (_,_) =>
            {
                foreach (var old in quick) menu.Items.Remove(old);
                quick.Clear();
                displayed.RemoveAll(n => n != unit.Suggestion?.Name);
                if (_liveScanner is not {} scanner) return;
                var ranked = await Task.Run(() =>
                {
                    var names = scanner.GetLiveReviewCandidates(unit, out var frame);
                    return (names, frame);
                });
                await menu.Dispatcher.InvokeAsync(() =>
                {
                    if (!menu.IsOpen || quick.Count>0) return;
                    foreach (string name in ranked.names.Where(n=>n!=unit.Suggestion?.Name && CanReviewOperator(n)))
                    {
                        var item=new MenuItem { Header=$"确认{name}" };
                        displayed.Add(name);
                        item.Click+=async (_,_)=>{
                            LiveMessage.Visibility=Visibility.Visible;
                            bool accepted = CanReviewOperator(name) && scanner.ConfirmLiveReviewName(unit,name);
                            LiveMessage.Text = accepted ? $"{unit.Mark.Slot} 已确认 · {name}" : "该格候选已变化，请重新打开菜单";
                            if (accepted && ranked.frame != null)
                                await scanner.SavePlayerCorrectionAsync(ranked.frame, unit.Mark.Slot, "右键·快捷确认", displayed.ToArray(), name);
                        };
                        menu.Items.Insert(menu.Items.IndexOf(review),item);
                        quick.Add(item);
                    }
                });
            };
        }
        review.Click += async (_,_) => await ReadField(unit);
        menu.Items.Add(review);
        var correct = new MenuItem {Header="更换干员并记住"};
        correct.Click += async (_,_) =>
        {
            var scanner = _liveScanner;
            FieldObservation? pickedFrame = null;
            var ranked = scanner?.GetLiveReviewCandidates(unit, out pickedFrame).Where(CanReviewOperator).ToArray();
            if (PickRunOperator(_operators.Values, unit.Name ?? "", ranked, liveReview: true)
                is not { Length: > 0 } name) return;
            LiveMessage.Visibility = Visibility.Visible;
            bool accepted = scanner?.SetLiveIdentity(unit, name) == true;
            LiveMessage.Text = accepted ? $"本局已记住 · {unit.Mark.Slot} {name}" : "该干员已移动，请重新选择";
            if (accepted && pickedFrame != null)
                await scanner!.SavePlayerCorrectionAsync(pickedFrame, unit.Mark.Slot, "右键·更换干员", ranked!, name);
        };
        menu.Items.Add(correct);
        var displayedFrame = _roster.Observations.LastOrDefault();
        var empty = new MenuItem { Header = "识别错误，此格为空" };
        empty.Click += async (_, _) =>
        {
            bool cleared = _liveScanner?.MarkLiveSlotEmpty(displayedFrame, unit) == true;
            LiveMessage.Visibility = Visibility.Visible;
            LiveMessage.Text = cleared ? $"{unit.Mark.Slot} 已标为空格" : "该格已更新，请重新打开菜单";
            if (cleared)
                await _liveScanner!.SavePlayerCorrectionAsync(displayedFrame!, unit.Mark.Slot, "右键·标为空格", displayed.ToArray(), "空格");
        };
        menu.Items.Add(empty);
        var ignore = new MenuItem { Header = "忽略（召唤物/非干员）" };
        ignore.Click += (_, _) =>
        {
            bool ignored = _liveScanner?.MarkLiveSlotEmpty(displayedFrame, unit, ignore: true) == true;
            LiveMessage.Visibility = Visibility.Visible;
            LiveMessage.Text = ignored ? $"{unit.Mark.Slot} 已忽略此处外观" : "该格已更新，请重新打开菜单";
        };
        menu.Items.Add(ignore);
        if (unit.Name is { Length: > 0 } name)
        {
            var displayedRoster = _roster;
            AddSaleItem(menu, name, () => _liveScanner?.SellLiveUnit(displayedRoster, unit) == true);
        }
        AddFeedbackItem(menu, unit.Mark.Slot);
        return menu;
    }

    private async Task ConfirmSuggestion(LiveUnit unit, FieldObservation? observed, string[] displayed)
    {
        LiveMessage.Visibility=Visibility.Visible;
        var scanner = _liveScanner;
        if (unit.Suggestion is not { } suggestion || !CanReviewOperator(suggestion.Name) || scanner?.ConfirmLiveSuggestion(unit) != true)
        {
            LiveMessage.Text = "该格候选已变化，请查看最新识别结果";
            return;
        }
        LiveMessage.Text = $"本局已记住 · {unit.Mark.Slot} {suggestion.Name}";
        if (observed != null)
            await scanner.SavePlayerCorrectionAsync(observed, unit.Mark.Slot, "同局位置建议", displayed, suggestion.Name);
    }

    private void AddSaleItem(ContextMenu menu, string name, Func<bool> sell)
    {
        var sale = new MenuItem { Header = "出售干员" };
        sale.Click += (_, _) =>
        {
            int before = _state.CountOf(name);
            LiveMessage.Visibility = Visibility.Visible;
            if (!sell()) { LiveMessage.Text = "干员已更新或无法出售，请重新打开菜单"; return; }
            int after = _state.CountOf(name);
            // The roster change queues a redraw that clears the old status message.
            Dispatcher.InvokeAsync(() => LiveMessage.Text = $"已出售 {name}（{before} → {after}）"
                + (before > 0 && after == 0 ? "，已同步购买清单" : ""));
        };
        menu.Items.Add(sale);
    }

    private void OnBoardFeedbackMenu(object sender, MouseButtonEventArgs e)
    {
        if (CreateBoardMenuAt(e.GetPosition(BoardCanvas)) is not { } menu) return;
        menu.PlacementTarget = BoardCanvas;
        menu.IsOpen = true;
        e.Handled = true;
    }

    internal ContextMenu? CreateBoardMenuAt(Point point)
    {
        var cell = BoardCellAt(point);
        return Visible(cell) ? CreateBoardMenu(cell) : null;
    }

    internal ContextMenu CreateBoardMenu(BoardCell cell)
    {
        var slot = new FieldSlot(cell.Col,cell.Row);
        var unit = ShowingLive ? VisibleUnits.FirstOrDefault(u => u.Mark.Slot == slot) : null;
        var menu = unit == null ? new ContextMenu() : LiveMenu(unit);
        if (unit == null)
        {
            if (ShowingLive && DisplayMap is { } map && GarrisonMap.CanDeploy(map.At(cell), false))
                AddMissingUnitItem(menu, slot);
            if (!ShowingLive && _working.FirstOrDefault(p => p.Value.Cell == cell).Key is { } key)
                AddPlanSaleItem(menu, key, slot);
            AddFeedbackItem(menu,slot);
        }
        return menu;
    }

    private void AddMissingUnitItem(ContextMenu menu, FieldSlot slot)
    {
        var item = new MenuItem { Header = "补录干员到此格" };
        item.Click += (_, _) => OpenSlot(slot);
        menu.Items.Add(item);
    }

    private void AddPlanSaleItem(ContextMenu menu, string key, FieldSlot? slot = null)
    {
        string name = NameOf(key);
        var shown = _plan;
        AddSaleItem(menu, name, () =>
        {
            if (!ReferenceEquals(shown, _plan) || ShowingLive || _state.CountOf(name) == 0) return false;
            int before = _state.CountOf(name);
            var roster = _liveScanner?.LiveRoster;
            bool soldLive = false;
            if (roster?.Observations.LastOrDefault() is { PersonalBoard: true })
            {
                var copies = roster.Units.Where(u => u.Name == name && !u.NeedsReview).ToArray();
                var live = slot is { } cell && roster.Map == CurrentMap?.Id
                    ? copies.FirstOrDefault(u => u.Mark.Slot == cell) : null;
                live ??= copies.Length == 1 ? copies[0] : null;
                if (live != null) soldLive = _liveScanner!.SellLiveUnit(roster, live);
            }
            _pins.Remove(key);
            _working.Remove(key);
            if (_selected == key) _selected = null;
            // Keys are numbered contiguously by the planner. Shift the surviving copies,
            // carrying their own pins and positions with them.
            bool shift = false;
            for (int i = 0; i < before; i++)
            {
                string current = PlacementKeys.Of(name, i);
                if (shift)
                {
                    string previous = PlacementKeys.Of(name, i - 1);
                    if (_pins.Remove(current, out var pin)) _pins.Add(previous, pin);
                    if (_working.Remove(current, out var position)) _working.Add(previous, position);
                    if (_selected == current) _selected = previous;
                }
                shift |= current == key;
            }
            if (!soldLive) ChangeCount(name, -1);
            if (_liveScanner != null) _roster = _liveScanner.LiveRoster;
            _recommendationRoster = _roster;
            _planCts?.Cancel();
            Reevaluate();
            ScheduleReplan();
            return true;
        });
    }

    private void AddFeedbackItem(ContextMenu menu, FieldSlot slot)
    {
        var roster = DisplayRoster;
        var observation = roster.Observations.LastOrDefault();
        var item = new MenuItem { Header = ShowingLive ? "这格识别有误" : "标记推荐站位有误",
            IsEnabled = observation is { Spectating: false } && observation.Map == DisplayMap?.Id };
        var mode = ShowingLive ? "实况" : _state.Mode switch { PlacementMode.Combat => "战斗", PlacementMode.Stacking => "叠层", _ => "平衡" };
        var plan = _recommended;
        var planPool = _recommendedPool;
        menu.Opened += (_,_) =>
        {
            var latest = _liveScanner?.LiveRoster;
            if (latest?.Observations.LastOrDefault() is not { Spectating: false } recent || recent.Game != observation?.Game ||
                latest.Map != roster.Map || latest.Round != roster.Round || !latest.Bought.SequenceEqual(roster.Bought)) return;
            if (latest.Units.Select(u => (u.Id,u.Mark.Slot,u.Name,u.IdentitySource))
                .SequenceEqual(roster.Units.Select(u => (u.Id,u.Mark.Slot,u.Name,u.IdentitySource)))) roster = latest;
        };
        item.Click += async (_,_) =>
        {
            var recommendation = $"视图：{mode} · 候选：{string.Join("、",Candidates().Select(c => c.Key))}";
            if (plan != null) recommendation += $" · 方案地图：{plan.Map.Id} · 该方案计算时的候选：{string.Join("、",planPool.Select(c => c.Key))} · 上阵：{string.Join("、",plan.Placed.Select(p => p.Key + " " + p.CellCode))} · 替补：{string.Join("、",plan.Bench.Select(b => b.Name))}";
            else recommendation += " · 暂无已计算方案";
            var purchase = RecognitionDiagnostics.Samples.Freeze().FirstOrDefault(s => s.Game == observation!.Game &&
                s.Round == roster.Round && s.Kind.StartsWith("实况购入", StringComparison.Ordinal));
            var sample = FieldFeedback.Mark(roster, slot, recommendation, purchase);
            string message;
            try
            {
                await Task.Run(() => FieldFeedback.Save(observation!.Game,sample));
                message = $"{slot} 已记录";
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            { message = $"标记保存失败：{ex.Message}"; }
            if (ShowingLive) { LiveMessage.Text = message; LiveMessage.Visibility = Visibility.Visible; }
            else SetStatus(message);
        };
        menu.Items.Add(item);
    }

    private void OnSyncReadField(object sender, RoutedEventArgs e)
    {
        if (_pendingBoard != null) HideCorrection();
        bool synced = _liveScanner?.SyncDisplayedField(_roster.Observations.LastOrDefault()) == true;
        LiveMessage.Visibility = Visibility.Visible;
        LiveMessage.Text = synced ? "已同步已确认干员，可切换查看推荐站位" : "棋盘已更新，请查看最新识别结果";
    }

    private async void OnSyncOperatorStatus(object sender, RoutedEventArgs e)
    {
        LiveMessage.Visibility = Visibility.Visible;
        if (!CanSyncOperators ||
            _liveScanner?.ReconcileDisplayedField(_roster, _ownership) is not { } result)
        {
            LiveMessage.Text = "棋盘已更新，请查看最新识别结果";
            RefreshOperatorSync();
            return;
        }
        _roster = _liveScanner.LiveRoster;
        _frozenCandidates = null;
        SyncTrackingPool();
        if (ShowingLive) ScheduleReplan();
        else
        {
            _recommendationRoster = _roster;
            _replanTimer.Stop();
            _ = ReplanAsync();
        }
        LiveMessage.Text = result.Pending > 0
            ? $"已补增 {result.Added} 份，还有 {result.Pending} 格待复核，补完后再点即可清理已卖干员"
            : result.Added == 0 && result.Removed == 0 ? "干员状态已与当前阵容一致"
            : $"已按当前阵容对齐干员状态（新增 {result.Added} 份、移除 {result.Removed} 份）";
        RefreshAll();
        SyncOperatorStatusButton.IsEnabled = false;
        try { await _settings!.SaveDeployPoolAsync(_state); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            LiveMessage.Text = $"干员状态已更新，保存失败：{ex.Message}";
            LiveMessage.Visibility = Visibility.Visible;
        }
        finally
        {
            SyncOperatorStatusButton.IsEnabled = true;
            RefreshOperatorSync();
        }
    }

    private async void OnReadField(object sender,RoutedEventArgs e) => await ReadField(null);
    private void OnReadFieldOptions(object sender, RoutedEventArgs e)
    {
        var menu = ReadFieldButton.ContextMenu;
        menu.PlacementTarget = ReadFieldOptions;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private async void OnReadOwnBoard(object sender, RoutedEventArgs e) => await ReadField(null, ownBoard: true);
    private async Task ReadField(LiveUnit? unit, bool ownBoard = false)
    {
        if (_readingField || _liveScanner == null) return;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!ShowingLive) _returnMode = ModeList.SelectedIndex;
        ModeList.SelectedIndex=0;
        HideCorrection();
        _readingField=true;
        LiveMessage.Visibility=Visibility.Visible;
        ReadFieldButton.IsEnabled=false;
        LiveMessage.Text=unit == null ? "正在识别阵容…" : $"正在复核 {unit.Mark.Slot}…";
        var previous = _liveScanner.LiveRoster.Observations.LastOrDefault();
        try
        {
            LiveMessage.Text = await _liveScanner.ReadLiveFieldAsync(unit, ownBoard);
            var roster = _liveScanner.LiveRoster;
            var observed = roster.Observations.LastOrDefault();
            bool explicitRead = unit == null && observed is not null && !ReferenceEquals(previous, observed)
                && LiveMessage.Text.StartsWith("上场", StringComparison.Ordinal);
            ShowLiveRoster(roster, explicitRead);
            if (IsVisible && explicitRead && observed is { Spectating: false })
            {
                var unknown = roster.Units.FirstOrDefault(u => u.Name == null);
                if (unknown != null) OpenSlot(unknown.Mark.Slot);
                else if (observed.UncertainSlots.Length > 0 && observed.PersonalBoard)
                    OpenSlot(observed.UncertainSlots[0]);
                else FinishCorrection($"阵容识别完成 · 已认出 {roster.Units.Count} 人");
            }
            if (unit == null && IsVisible)
                _ = Dispatcher.InvokeAsync(() => HongxueCompanion.Core.AppLogger.Info("LiveField",
                    $"manual click-to-render-queue={System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1}ms"),
                    System.Windows.Threading.DispatcherPriority.Loaded);
        }
        finally { _readingField=false; ReadFieldButton.IsEnabled=true; }
    }
    private void OnChooseFieldSlot(object sender,RoutedEventArgs e)
    {
        ModeList.SelectedIndex=0; _reviewSlot=true; LiveMessage.Visibility=Visibility.Visible;
        LiveMessage.Text="点场上或整备区的一名干员进行复核";
    }
}
