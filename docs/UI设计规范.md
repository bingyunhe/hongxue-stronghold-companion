# UI 设计规范

本规范供本地 AI 编程代理和 GitHub 贡献者共同使用。修改 WPF 页面、代码创建的控件、弹窗或主题前，先找同一页面已有的组件，再查下表选资源。提交前完成 [UI PR 必检清单](#ui-pr-必检清单)。

## 先决定玩家需要看到什么

- **首屏优先保留当前决策。** 标题和主操作先占位，正文给名称与结果，次要来源、统计和解释放在下方或详情卡。非活跃项降低视觉权重，选中、警告和禁用要有文字、图标或形状提示，不能只靠颜色。
- **区分空、未知和零。** 无贡献的零计数省略。确实为零且影响判断的值保留。待复核用明确提示，无数据或数据源回退时隐藏依赖它的增强区块，不显示空卡或假零。
- **让主视口稳定。** 棋盘等核心内容位置固定。可变条数、折叠详情和辅助提示放在其下方，不按条数上下搬动。列表刷新保留有效选择和滚动位置。
- 所有尺寸按 DIP 设计。相邻图文间隔优先 4，竖条到标题 6，卡片间 6 或 8，内容内边距 10 或 12，弹窗水平留白 14。先继承现有样式，局部覆盖要能解释具体空间约束。

## 主题与资源

[生成器](../tools/gen_themes.py) 定义三套风格，每套有 `Light` 和 `Dark`。下表数值在同一风格的日夜版相同。

| 风格 | 明暗资源文件 | 卡 / 行 / 小控件 / Pill / 点圆角 | 标题底边厚度 | 数字字体 |
| --- | --- | --- | --- | --- |
| 终端 | `Terminal.Light.xaml`、`Terminal.Dark.xaml` | 8 / 6 / 5 / 6 / 2 | 1 | Barlow Semi Condensed |
| 乌萨斯 | `Ursus.Light.xaml`、`Ursus.Dark.xaml` | 3 / 2 / 2 / 2 / 1 | 3 | Oswald |
| 可露希尔 | `Closure.Light.xaml`、`Closure.Dark.xaml` | 10 / 8 / 5 / 8 / 2 | 2 | Barlow Semi Condensed |

每份[主题字典](../src/HongxueCompanion.App/Resources/Themes/)现有 **124 个键**，包括 111 个 `SolidColorBrush`、3 个渐变 `Color`、7 个 `CornerRadius`、行半径数值 `RowRadiusValue`、`TitleDecorThickness` 和 `NumberFontFamily`。圆角依次取 `CardCornerRadius`、`RowCornerRadius`、`ControlSmallCornerRadius`、`PillCornerRadius`、`DotCornerRadius`。另两个头像键 `AvatarCornerRadius`、`AvatarSmallCornerRadius` 恒为 0。

**修改主题值或增加键只改生成器，然后在仓库根目录执行以下命令。** 一并检查并提交六份生成结果，禁止直接手改生成文件。同一键在六份中须同名、同类型。新增语义同步更新本表。

```powershell
python -B tools/gen_themes.py src/HongxueCompanion.App/Resources/Themes
git diff -- src/HongxueCompanion.App/Resources/Themes
```

### 颜色速查

表内用 `/` 分隔功能相近的键。带括号的写法按选项展开，例如 `Tier(1…6)Brush` 表示 `Tier1Brush` 至 `Tier6Brush`。

| 用途 | 选用的资源与配对 |
| --- | --- |
| 页面层级 | `PanelBackgroundBrush` 为整页底，`CardBackgroundBrush` 为一级卡，`SectionBackgroundBrush` 为卡内分区，`CardHoverBrush` 为悬停表面。输入用 `InputBackgroundBrush`，覆盖层用 `InputOverlayBrush` |
| 浮层 | 摘要、通知、遮罩上的内容卡分别用 `SummaryBackgroundBrush`、`ToastBackgroundBrush`、`MaskCardBackgroundBrush`。半透明底必须检查与真实背景的合成效果 |
| 正文和边界 | `TextPrimaryBrush` 给名称、关键值和正文，`TextSecondaryBrush` 给说明。内部细分割用 `LineBrush`，轮廓用 `BorderBrush`，弱边界用 `SoftBorderBrush` |
| 标题 | `TitleBackgroundBrush` 配 `TitleTextBrush`、`TitleMutedBrush`。状态块用 `TitleChipBrush` 和 `TitleChipBorderBrush`，装饰线用 `TitleDecorBrush`，设置选中用 `SettingsActiveBrush` |
| 强调 | `AccentBrush` 用于可读文字、链接和数值，`AccentSolidBrush` 用于实心竖条、点和选中底，实心底配 `OnAccentBrush`。主操作用 `PrimaryActionBrush` 与 `PrimaryActionHoverBrush`，复用 `DialogPrimaryButton` 的对比字色 |
| 强调层次 | `Accent(Faint/Subtle/Soft/Tint/Medium)Brush` 用于层次由弱到强的衬底，`Accent(Border/StrongBorder)Brush` 用于轮廓，`Accent(Hover/Pressed)Brush` 用于反馈。筛选用 `FilterSelectedBrush`、`FilterSelectedTintBrush`、`FilterSelectedSoftBrush` |
| 中性反馈 | `Neutral(Faint/Tint/Surface/Hover/Pressed/Strong)Brush` 适合普通区域和交互反馈。表头用 `HeaderSurfaceBrush`，滚动轨道和滑块用 `ScrollTrackBrush`、`ScrollThumbBrush` |
| 成功 | `SuccessBrush` 用于标记，文字优先 `SuccessTextBrush`，底用 `SuccessTintBrush`。另有 `SuccessBorderBrush`、`SuccessHoverBrush` |
| 提醒 | `WarningBrush` 用于标记，`WarningTextBrush` 配 `WarningTintBrush`，弱提示可用 `WarningMutedBrush` |
| 危险、禁用候选或删除 | `DangerBrush` 直接配 `DangerTintBrush`。另有 `Danger(Muted/Soft/Border/Hover/Pressed)Brush`。一般不可操作的控件用禁用态，不涂成错误色 |
| 精锐 | `EliteBrush` 用于标记和边框，`EliteTextBrush` 配 `EliteTintBrush`。精锐与等阶分别表达 |
| 等阶 | Ⅰ灰、Ⅱ绿、Ⅲ蓝、Ⅳ紫、Ⅴ金、Ⅵ绯红。正文用 `Tier(1…6)Brush` 配同阶 `Tier(1…6)TintBrush`。深底角标用 `TierAvatarBackgroundBrush` 配 `TierAvatar(1…6)Brush` |
| 追踪与规划 | `TrackingBrush` 表示追踪。`AvailableBrush` 配 `AvailableTintBrush`，`FinalBrush` 配 `FinalTintBrush`，过渡用 `TransitionBrush`、`TransitionTextBrush`、`TransitionTintBrush`。攻略置顶用 `GuidePinnedBrush` 配 `GuidePinnedTextBrush` |
| 战略 | `StrategyTowerBrush`、`StrategyTileBrush`、`StrategyTileBorderBrush`、`MasterTileBorderBrush` 用于图块。徽标用 `StrategyBadgeBrush` 和 `StrategyBadge(Border/Text)Brush`，大师变体用 `MasterBadge(Border/Text)Brush` |
| 导航 | 主标签用 `TabBarBackgroundBrush`、`TabTextBrush`、`TabActiveBrush`、`TabActiveBarBrush`、`TabActiveBackgroundBrush`、`TabHoverTextBrush`、`TabHoverBackgroundBrush`。行渐变色取 `RowGradient(Start/Middle/End)Color` |

[ThemeManager.Apply](../src/HongxueCompanion.App/ThemeManager.cs) 更新已绑定的画刷颜色，替换圆角、字体等资源，并重新指定三个运行时别名。面板次级标签用 `PanelTabActiveBrush`，规划页选中和导航用 `PlannerTabActiveBrush`、`PlannerNavigationBrush`。乌萨斯亮色主标签栏仍是深底，终端亮色的规划导航另有配色。不要根据亮暗自行推算前景。

### 正确引用

```xml
<Border Style="{StaticResource SettingsCard}">
    <TextBlock Text="待复核" Foreground="{DynamicResource WarningTextBrush}"
               Background="{DynamicResource WarningTintBrush}" TextWrapping="Wrap"/>
</Border>
```

- 主题画刷、运行时别名、圆角、颜色和字体必须用 `DynamicResource`，严禁 `StaticResource` 引用主题画刷。静态样式、模板、图标和转换器可用 `StaticResource`。不要定义同名局部资源遮住主题键。
- 代码建控件优先用 `label.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush")`。一次性 `FindResource` 获取的字体、圆角或派生画刷可能在切换后保留旧值。确需重绘时响应 `ThemeManager.Changed` 并在卸载或关闭时解绑。
- 禁止写死 `#RRGGBB`、`#AARRGGBB`、短十六进制色、`Colors.*`、`Brushes.*` 或用固定 RGB 参数绕过主题。仅透明命中层、遮罩、固定对比底等有明确设计意图的少数情形可例外，须就地注释用途与对比依据。透明命中层可写 `Background="Transparent"`，其余优先封装为语义资源。历史白名单只减不增，注释不能令测试自动放行。

## 排版与组件

优先复用 [Styles.xaml](../src/HongxueCompanion.App/Resources/Styles.xaml)。表中的页面局部样式只在各自资源作用域有效。跨页复用前先确认资源可见性。

| 场景 | 约定 |
| --- | --- |
| 信息层级 | 9–10 用于短角标，11 用于说明和 `SettingsCaption`，12 用于常规输入和正文，13–14 加粗用于标题，16 及以上留给关键指标。数字、计数和价格用 `FontFamily="{DynamicResource NumberFontFamily}"`，中文沿用正文或字体回退，不引入像素数字字体 |
| 标题及操作 | 主窗沿用 `TitleBarButton`。独立弹窗用 `DialogTitleBar`（高 40）、`DialogTitleText`（13 加粗，长标题省略）、`DialogCloseButton`、`DialogFooter`。确认、次要和危险操作分别用 `DialogPrimaryButton`、`DialogSecondaryButton`、`DialogDangerButton` |
| 分区 | 参考 `EnemyView.SectionBar`、`SklandHistoryView.SectionMark`，3×12 的 `AccentSolidBrush` 竖条，右距 6，配简短标题。子区用分隔线或浅底，避免重复叠卡 |
| 卡片 | 列表用 `ItemCardBorder`（1 边、内距 10、下距 6），设置和弹窗正文用 `SettingsCard`（内距 10）。战绩页的 `HistoryCard` 在此基础上用内距 11,9 和下距 8 |
| 胶囊和筛选 | 小型固定胶囊参考 `HistoryPill`（圆角 6、内距 7,2）。使用主题形状的组件沿用 `PillCornerRadius`。禁止 `CornerRadius="99"`。小盟约胶囊只放文字，独立列表行或大图标按钮再用 `CovenantIcon`。交互筛选用 `FilterTogglePill`、`FilterChipToggle`，分段切换用 `SegmentedListBox` |
| 折叠卡 | 参考 `EnemyView.DetailSection`、`SklandHistoryView.MemberFold`。`Expander` 标题行可点，箭头反映展开状态，收起后不留正文占位。保留键盘操作和已有 Loaded 处理，避免内层按钮触发整卡开合 |
| 输入 | 新增单行输入用 `CompactSingleLineTextBox`（高 32、字号 12、内距 9,0），宽随容器。长文单独设置换行、最大高度和滚动。实际输入后检查清空按钮、光标与文字不会重叠 |
| 列表 | 用 `SidePanelCardList` 或 `SidePanelScrollViewer`。后者默认右侧预留 10，细滚动条覆盖显示，出现时内容宽度不跳。不要用额外的外层滚动容器破坏虚拟化。保留 `FocusVisualStyle="{x:Null}"` 与已有键盘状态样式，禁止为了去虚线统一关闭可聚焦性 |

### 头像与棋盘

- 干员和装备头像及外环保持正方形。开关、主题单选和匹配模式使用独立的 `ControlSmallCornerRadius`。固定头像在 XAML 引用 `AvatarSizeXs/Sm/Md/Lg/Xl`，代码引用 `AvatarSizes.Xs/Sm/Md/Lg/Xl`。行内标签用 20，紧凑缩略图用 24，带文字的成员行和统计用 30，主卡片与选择器用 34，详情大图用 44。横向头像条用 `WrapPanel`，阵容、攻略、战绩列表采用 34×34 头像、间隔 2，保持 36 DIP 步长。棋盘、自适应方格、商店遮罩示例和导出海报按各自布局处理。
- 34×34 或 30×30 列表头像上不叠等阶。有横排名字时用 `OperatorNameTier` 与名字底线对齐。仅窄多列竖排或纯图标格可用左上贴边深底等阶标，`Margin="0"`、`CornerRadius="0"`。
- 对局列表和详情中的 Boss 先普通、后隐秘，同类保持原顺序。战报海报只展示已击杀的 Boss，顺序一致。列表和海报头像使用 `AvatarSizeSm`（24×24 DIP），普通用 1 DIP `LineBrush` 直角框，隐秘用 2 DIP `EliteBrush` 直角金框，不叠“隐”字。已击杀时右下显示 9×9 DIP 绿勾，未击杀时仅头像内容降至 50% 不透明度，边框保持清晰。
- 战绩列表、详情阵容、回合回放和战报海报统一用 2 DIP 的 `EliteBrush` 金框表示精锐，不叠精锐角标。部署棋盘格左上留给精锐 `★`，右下留给 `EquipmentVisual.WithBadges` 装备条，朝向箭头置于对应边中点。冲突时移走等阶标，保留精锐和装备。装饰不截获指针。核对满装备、四向、镜像和边缘格。可参考 [战绩站位](../src/HongxueCompanion.App/Views/SklandHistoryView.Formation.cs) 与 [部署页](../src/HongxueCompanion.App/Views/DeployView.xaml.cs)。

### 悬浮详情、滚轮与焦点

- 详情复用 [HoverDetails](../src/HongxueCompanion.App/Controls/HoverDetails.cs) 和 [PanelToolTip](../src/HongxueCompanion.App/Controls/PanelToolTip.cs)。图鉴可用 `ReferenceDetailsFrame`（宽 280、内距 13、卡片底和强调边），装备卡宽 288。长正文用覆盖式滚动，不能依赖固定屏高。
- 干员卡、装备格沿用 `ToolTipService` 的首次延迟 250 ms、间隔 0 ms、显示时长设置 60000 ms。盟约用 `CovenantInitialDelay` 250 ms 和 `CovenantSwitchInterval` 800 ms。`HoverDetails` 自己管理打开后的生命周期，移出延迟 150 ms，移到卡内取消关闭。遵守提示开关和已有攻略窗例外。
- 悬浮卡不抢焦点或鼠标捕获。目标卸载、隐藏、换数据、主窗失活或来源滚离时关闭。卡内滚轮由 `ForwardWheel` 转交可滚区域，每刻度 48 DIP，避免底页跟滚。普通页面在内层到边时检查外层能否继续滚。测试 Tab、Shift+Tab、确认、取消和关闭后的焦点返回。

## 布局、缩放与窗口

1. **先验窄宽。** 主侧栏基准宽 310，范围 280–400，应用缩放后受工作区限制。以 280、310、400 DIP 检查。右侧操作放 `Auto` 列，名称放 `*` 列。标签和多按钮用 `WrapPanel`，正文用 `TextWrapping="Wrap"`，单行用 `TextTrimming="CharacterEllipsis"` 并提供全文入口。不可拆的短组合才用 `Viewbox StretchDirection="DownOnly"`，不要缩小整页来掩盖截断。
2. **分清 Windows DPI 和应用缩放。** 检查 100%、125%、150% 显示缩放及页面独立缩放。以目标屏工作区和实际客户区为准，跨屏重新测量。沿用 [WindowUiScale](../src/HongxueCompanion.App/Windows/WindowUiScale.cs)、`ScaledViewport` 和来源页 `PageTargetProperty`。弹出菜单、下拉框和提示继承来源缩放，避免重复乘 DPI。悬浮卡按工作区除以 DPI 和来源缩放，高度上限 700。
3. **让窗口始终可操作。** 独立业务窗以 `Border` 为内容根，设置正确的 `Owner`，按现有方式居中并限制在工作区。新建带纵向滚动的弹窗给初始高度、可调整尺寸和受限内容区，禁止叠加 `SizeToContent="Height"`。标题和底部操作保持可达。调整主窗置顶时同步保持可见 `OwnedWindows` 在其上，使用 `SWP_NOACTIVATE` 避免抢焦点。
4. **开窗状态下切换。** 通过 `ThemeManager.Apply` 统一切换。主窗、已打开的独立窗、固定卡和菜单都要同步更新。检查标题、底色、输入、图表、数字字体与圆角。可露希尔亮暗两版重点检查提示、提醒和弹窗的合成对比度。离屏分享图先铺不透明底，目标视觉树和 `DrawingVisual` 使用 `Grayscale` 与 `Ideal`，在 `finally` 恢复本地值。
5. **保持界面响应。** 禁止在 UI 线程同步读写磁盘、请求网络或阻塞等待异步结果。异步取得数据再回 UI 线程更新控件，处理关闭、取消、过期结果与可恢复的失败。高频刷新复用现有容器和虚拟化。

## UI PR 必检清单

AI 与外部贡献者共用此清单，PR 说明列出实际覆盖、失败和未验证项。

- [ ] 复用页面已有样式与语义键，确认没有新增裸色、同名资源遮蔽或静态主题引用。改生成器时复核全部六套输出。
- [ ] 提供脱敏示例数据截图，至少覆盖亮、暗两版，窄宽和常用宽度，以及相关关键状态（空、加载、错误、选中、悬停、禁用、展开、长名称或满格）。注明主题、宽度、Windows DPI 与应用缩放。不得提交私有游戏原图、个人配置、账号或日志中的敏感信息。
- [ ] 验证 100%–150% DPI、小工作区和实际复用弹窗。检查热切换、滚动条显隐、滚轮边界、键盘焦点、置顶遮挡及错误恢复。共享样式或主题变更覆盖三种风格的日夜版。
- [ ] WPF 单测窗体不超过 800×600，按实际客户区断言，兼顾 1024×768 CI 桌面。图片比较用 `UiVisualAssertions.AssertImagesEquivalent`，采样前用 `EnsureVisibleForContrast`。私有样本测试标记 `[Trait("Category", "LocalScreenshot")]`，保留既有断言。
- [ ] 先跑受影响用例。下面的命令涵盖静态检查和公开界面回归。其余公开检查见[贡献指南](../CONTRIBUTING.md)。

```powershell
dotnet test src/HongxueCompanion.Tests/HongxueCompanion.Tests.csproj -c Release --filter "FullyQualifiedName~HongxueCompanion.Tests.Views.&Category!=LocalScreenshot"
```

[UiDesignGuardTests](../src/HongxueCompanion.Tests/Views/UiDesignGuardTests.cs) 比对六份主题的键与类型，检查 XAML 静态引用以及 XAML 和 C# 的固定色。主题生成文件和矢量 Logo 不参加业务颜色扫描。清掉历史颜色时同步缩减对应文件、颜色的登记次数，移除最后一处时删除条目。静态扫描无法判断合成对比度、布局截断、运行时派生颜色或焦点行为，仍需按上表实测。
