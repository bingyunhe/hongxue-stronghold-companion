<div align="center">
  <img src="docs/images/hongxue-logo-large.png" width="180" alt="鸿雪·卫戍助手图标"/>
  <h1>鸿雪·卫戍助手</h1>
  <p>Hongxue Stronghold Companion</p>
  <p><strong>简体中文</strong> · <a href="README.en.md">English</a></p>
  <p>《明日方舟》卫戍协议侧边辅助工具，基于 MaaFramework 提供实时画面识别。</p>
  <p>
    <img src="https://img.shields.io/badge/Windows-x64-0078D4?style=flat-square" alt="Windows x64"/>
    <img src="https://img.shields.io/badge/.NET-8-512BD4?style=flat-square" alt=".NET 8"/>
    <img src="https://img.shields.io/badge/game-卫戍协议·规程-087F78?style=flat-square" alt="卫戍协议·规程"/>
    <a href="LICENSE"><img src="https://img.shields.io/badge/License-Apache%202.0-516376?style=flat-square" alt="Apache 2.0"/></a>
  </p>
  <p>
    <a href="https://github.com/bingyunhe/hongxue-stronghold-companion/releases/latest"><strong>GitHub Releases 下载</strong></a> ·
    <a href="https://mirrorchyan.com/zh/projects?rid=hongxue-stronghold-companion"><strong>Mirror酱 高速下载</strong></a> ·
    <a href="https://qm.qq.com/q/x5Z2uPdJRK">QQ 反馈群 1104531618</a> ·
    <a href="docs/问题排查指南.md">问题排查指南</a> ·
    <a href="https://github.com/bingyunhe/hongxue-stronghold-companion/issues">问题反馈</a>
  </p>
</div>

## 功能速览

| 模块 | 可以做什么 |
| --- | --- |
| **图鉴** | 切换干员、装备、策略、首领和机变，查询敌人轮选、开局建议与精锐前后的技能差异。 |
| **追踪** | 在商店标记购买目标，查看实时牌库余量与单刷出率，核对干员状态，用地图模拟排站位，打开攻略浮窗看当前阶段。 |
| **阵容与森空岛** | 管理我的阵容，浏览森空岛攻略广场，导入完整攻略，分阶段编辑并发布。 |
| **规划** | 自动推荐阵容，或设置目标后比较道中路线。自选名单最多 12 人，本局携带上限为 2+2。 |
| **对局** | 通过旁路实时监听同步本局信息，查看禁用盟约、隐藏首领与整局波次预知，点击回合预览路线。 |
| **战绩** | 在独立栏同步森空岛战绩，查看赛季三榜与近 10 场叠层，按策略筛选并逐回合复盘。 |

## 界面预览

点击图片查看原图。截图使用开发版界面和示例数据，阵容与战绩均为模拟内容。已发布功能见[版本说明](https://github.com/bingyunhe/hongxue-stronghold-companion/releases/latest)。

<table>
  <tr>
    <th width="33%">干员图鉴</th>
    <th width="34%">追踪 · 购买清单</th>
    <th width="33%">我的阵容</th>
  </tr>
  <tr>
    <td align="center"><a href="docs/images/operators.png"><img src="docs/images/operators.png" width="256" alt="按等阶筛选干员，查看核心和附加盟约"/></a></td>
    <td align="center"><a href="docs/images/tracking.png"><img src="docs/images/tracking.png" width="240" alt="购买清单中的回合范围、目标精锐和完成状态"/></a></td>
    <td align="center"><a href="docs/images/lineups.png"><img src="docs/images/lineups.png" width="238" alt="按本局可用状态筛选阵容并开始追踪"/></a></td>
  </tr>
  <tr>
    <th>规划阵容 · 自动推荐</th>
    <th>卫戍战绩 · 赛季概览</th>
    <th>地图模拟 · 推荐站位</th>
  </tr>
  <tr>
    <td align="center"><a href="docs/images/planner-results.png"><img src="docs/images/planner-results.png" width="242" alt="比较两套主盟约阵容的叠层和运营顺序"/></a></td>
    <td align="center"><a href="docs/images/history-overview.png"><img src="docs/images/history-overview.png" width="192" alt="常用策略、盟约和干员三榜及近 10 场叠层曲线"/></a></td>
    <td align="center"><a href="docs/images/deploy.png"><img src="docs/images/deploy.png" width="256" alt="雪原地图上的敌人路线和八人推荐站位"/></a></td>
  </tr>
  <tr>
    <th colspan="3">阵容编辑器 · 分阶段配置干员、装备与目标盟约</th>
  </tr>
  <tr>
    <td colspan="3" align="center"><a href="docs/images/lineup-editor.png"><img src="docs/images/lineup-editor.png" width="760" alt="莱塔尼亚阵容的阶段、干员等阶、精锐选择与盟约进度"/></a></td>
  </tr>
</table>

<details>
<summary>查看更多界面与主题截图</summary>

| 深色主题 · 双列干员 | 装备图鉴 |
| :---: | :---: |
| <a href="docs/images/operators-dark.png"><img src="docs/images/operators-dark.png" width="300" alt="终端深色主题双列干员图鉴"/></a> | <a href="docs/images/equipment.png"><img src="docs/images/equipment.png" width="292" alt="按等阶查看普通装备与转职装备"/></a> |

| 干员详情 · 普通与精锐对照 | 对局信息 · 本局概览 |
| :---: | :---: |
| <a href="docs/images/operator-details.png"><img src="docs/images/operator-details.png" width="312" alt="遥的技能数值变化与精锐新增效果"/></a> | <a href="docs/images/run-info.png"><img src="docs/images/run-info.png" width="244" alt="本局禁用干员、首领血量和特训敌人"/></a> |

</details>

## 功能详解

<details>
<summary><strong>实时识别</strong> · 录入本局信息、识别商店与敌人</summary>

「设置 → 游戏」中的旁路实时监听默认开启，支持 PC 客户端与受支持模拟器的直连和本地回环代理，可同步本局信息、商店和站位。标题栏图钉左侧绿灯表示已收到游戏事件，黄灯表示正在启动或等待连接、数据，红灯表示异常并自动回退视觉识别。悬停可看详情，关闭监听后指示灯隐藏。使用雷神等加速器时，若红灯提示未收到明文数据，请关闭加速器的「主机驱动」或切换到路由/虚拟网卡模式。

需要补录时，打开游戏的本局信息页，按默认快捷键 `Ctrl+Shift+/`，其中 `/` 是主键盘上与 `?` 共用的键。

- **中途加入**　开启「中途启动自动识别对局信息」后，助手会在合适的时机打开信息页，录入后返回棋盘。开启「每回合自动识别小怪」会在备战阶段自动打开敌人面板，也可在地图模拟中手动识别。
- **逛商店**　支持终端、乌萨斯齐心团和可露希尔主题。在「设置 → 游戏 → 商店追踪标记」可自定义图标或文字、位置和颜色，并按阵容阶段或装备类型设置标记优先级。标题栏的 `终端 ? · 回合 ?` 会随识别结果更新，购买清单同时显示资金和升级费用。
- **核对敌情**　在「对局」查看可用核心盟约、禁用详情、首领与特训敌人。首领血量按模式和难度显示，可展开隐藏首领详情，开局前开启旁路实时监听即可使用全模式整局波次预知，点击「预看」查看路线。休整期选定的悬赏即时同步到对局、地图模拟和本地复盘。

</details>

<details>
<summary><strong>图鉴与查询</strong> · 从开局建议查到精锐差异</summary>

| 入口 | 查询方式 |
| --- | --- |
| 干员 | 输入名称或拼音首字母，按等阶、盟约、特质和触发时机筛选。切到自选干员可管理名单、查看开局建议。 |
| 装备 | 按名称、效果、等阶或转职类型查找，查看价格、普通与精锐数值及可提供该装备的干员。 |
| 策略、首领、机变 | 查策略效果和首领机制，进入「机变」查看敌人轮选与联合增益。 |

悬停头像查看详情，固定后可切换天赋、技能和模组。选「对照」可查看高亮的精锐数值与新增效果，选「普通」或「精锐」可单独阅读对应说明。

</details>

<details>
<summary><strong>追踪、浮窗与阵容</strong> · 从一篇攻略生成购买清单</summary>

1. 在「阵容 → 森空岛」浏览攻略广场，打开详情核对阶段和本局可用情况，点击「导入完整攻略」。也可在「我的阵容」导入分享链接或阵容 JSON。
2. 在编辑器检查回合范围、干员与精锐、技能和模组，分配装备与候选装备，核对右侧目标盟约进度。保存后可分享阵容或登录森空岛发布攻略。自定义阵容可勾选「允许重复干员」，在同一阶段多次选择同一干员。同名干员只计一人，森空岛攻略同一阶段仍不能重复。
3. 在「我的阵容」点击「追踪」。按回合自动切换或手动选择阶段，打开攻略浮窗查看讲解。阶段切换会保留获取与精锐进度。

**清单和持有状态分开管理。** 购买清单记录目标，干员状态记录实际持有数量与精锐情况。开启「自动标记购买」后，助手会根据商店画面更新记录，漏记时可手动补正。开启「同时追踪多个队伍」可合并需求，关闭时追踪新阵容会替换原清单。在购买清单点击干员旁的「持续」，或在阵容编辑器勾选「持续追踪」，可让当前有效阶段内未过期的目标在获取或精锐后继续显示商店标记。

</details>

<details>
<summary><strong>智能规划与地图模拟</strong> · 比较成型阵容和道中路线</summary>

新建方案从「阵容 → 规划阵容」开始，已有队伍可直接在「我的阵容」修补。

| 起点 | 操作与结果 |
| --- | --- |
| 自动推荐 | 选择策略和必带干员，比较主盟约候选、叠层估算与「先小后大」「先大后小」两种打法。 |
| 设置目标 | 选择核心与附加盟约的Ⅰ / Ⅱ档目标，按 8 / 9 人和转职次数比较方案。打开「道中路线」看各阶段的过渡干员与留牌建议，可保存或直接追踪。 |
| 修补已有阵容 | 从「我的阵容」中受禁用影响的队伍进入修补预览，逐阶段核对替补和未补齐的缺口。 |

**自选上限**　名单最多 12 人，Ⅴ阶、Ⅵ阶各最多 6 人。本局各阶最多携带 2 人（2+2）。已录入携带信息时，规划只使用本局携带的自选干员。

**地图模拟**　在「追踪 → 地图模拟」核对实况棋盘与整备区，按最新持有重算推荐站位。可手动选图、调整位置和朝向。识别本回合小怪后，可对照敌人路线判断拦截位置，虚线表示候选或近似路线。地图模拟与对局页均可悬浮查看 194 种普通小怪的基础面板和能力说明，以及领袖与悬赏详情。旁路可同步站位，也可在休整阶段点击「识别阵容」，从旁边的下拉菜单选择一格复核。

</details>

<details>
<summary><strong>卫戍战绩</strong> · 查看赛季表现，回看单局</summary>

在顶部独立的「战绩」栏扫码或粘贴 Cred 直连森空岛。战绩与攻略共用一次登录，可切换角色。同步后可按赛季和版本阶段查看统计。

- **官方生涯与个人战报**　查看胜场、奖杯、特殊策略标识和近 14 周活跃度。五段式个人战报汇总本命策略、常用干员、赛季高光、称号和近 16 周活跃度，可复制或保存为不含 UID 的长图。
- **赛季信息**　查看场次、完成率、首领击杀和游戏时长。策略、盟约、干员三榜可分别切换「常用」和「最强」，下方曲线展示近 10 场叠层。
- **对局记录**　按策略和模式筛选，再选择只看完成、失败或收藏的对局，打开单局详情核对干员、装备和盟约。同步超时后仍可能显示本地存档，排查时先核对同步提示。
- **战绩总览 | 逐回合复盘**　有关联本地记录的对局可在两个子页间切换，逐回合查看收支、升本、休整 APM、血量与漏怪明细（如有）、装备变化，并在 9×4 红蓝门站位图上回看开战阵型和敌人路线。中途重开助手，恢复同一局的旁路数据后可从有效草稿续记。开战站位图会为记录了朝向的场上干员显示方向标识。

</details>

<details>
<summary><strong>设置、快捷键与配置管理</strong> · 四页设置与导入备份</summary>

| 设置页 | 常用选项 |
| --- | --- |
| 游戏 | 商店主题、游戏连接、开局后跳转和多队伍追踪。在「追踪与自动识别」关闭「自动识别总开关」后，后台识别与游戏内叠层停用，仍可手动截屏录入和识别小怪。 |
| 界面 | 主题与深浅色、分页面缩放、悬浮窗、侧栏位置、置顶和关闭行为。「导航栏」可用 ↑ / ↓ 调整图鉴、追踪、阵容、对局、战绩五栏的顺序，切换显隐或恢复默认，至少保留一栏。「战绩」可独立缩放。开启自动识别时，收起到托盘后仍会继续识别。 |
| 按键 | 设置截屏录入、识别小怪、显示/隐藏助手、攻略浮窗显隐四组快捷键。若提示组合键已被占用，换一组再试。 |
| 关于 | 检查更新、配置下载加速、打开配置目录、导入导出配置、导出反馈包。 |

在「关于」的「配置保存路径」旁点击「打开目录」。`settings/` 存放软件设置，`data/` 存放自选、持有、追踪和战绩缓存，`lineups/` 存放阵容与排序，`backups/` 存放备份。

可导出完整配置、软件配置或阵容配置。选择配置包并确认导入后，完全退出助手（包括托盘）再手动启动。助手会在启动时应用导入，并保留导入前备份。

</details>

## 快速开始

支持 **Windows 10 / 11 x64**，可连接《明日方舟》PC 客户端或 MuMu、雷电等安卓模拟器。

1. **下载**　从 [GitHub Releases](https://github.com/bingyunhe/hongxue-stronghold-companion/releases/latest) 的 Assets 选择以 `-win-x64.zip` 结尾的文件，或从 [Mirror酱](https://mirrorchyan.com/zh/projects?rid=hongxue-stronghold-companion) 下载。
2. **解压并启动**　将压缩包完整解压到独立目录，保留整个 `app` 文件夹，双击根目录的 `HongxueCompanion.exe`。独立运行包无需另装 .NET 与 WebView2。
3. **连接游戏**　在「设置 → 游戏」选择对应的商店主题或开启自动识别。「游戏连接」的自动模式优先连接 PC 客户端，多开或连接异常时可[手动选择模拟器](#连接-mumu--adb)。

> [!TIP]
> 在「设置 → 关于」检查更新。可填写 Mirror酱 CDK 加速下载。更新专用网络代理支持 HTTP / SOCKS5，留空跟随系统代理，仅作用于检查更新和下载，不影响森空岛。
>
> 个人配置默认保存在 `%APPDATA%\HongxueCompanion\`，按 `settings / data / lineups / backups` 分层存放。旧版升级后首次启动会自动迁移，无需手动搬移文件。

## 连接 MuMu / ADB

PC 客户端使用窗口直接采集时，游戏窗口被遮挡也能识别，请勿最小化。可在「游戏连接」切换截屏方式并查看耗时。模拟器可通过 ADB 后台截图。

<details>
<summary>手动选择模拟器实例、窗口和游戏屏幕</summary>

1. 打开模拟器中的《明日方舟》，设置横屏 16∶9，例如 1920×1080 或 1280×720。
2. 在「设置 → 游戏 → 游戏连接」选择「模拟器 / ADB」，点击「发现设备」。未发现实例时，展开「手动填写 ADB 路径与地址」。
3. 选择对应的游戏窗口和游戏屏幕。多开时核对实例，必要时点击「刷新屏幕」，再点击「测试并应用」。
4. 若能识别但商店标记位置有偏差，优先检查叠加层跟随的窗口及游戏屏幕是否匹配。

</details>

## 当前数据与限制

| 项目 | 范围 |
| --- | --- |
| 数据版本 | 卫戍协议·规程·序列 I，`act3autochess / V3_1_1`。仓库收录 146 条干员数据、76 条自选候选、70 件装备、26 个盟约和 61 项策略。图鉴会按版本和筛选条件调整可见数量。 |
| 识别 | 布局、缩放或动画可能导致漏读。核对本局信息和持有状态后再规划。ADB 需要横屏 16∶9。 |
| 规划与站位 | 支持 10 张地图。叠层、站位和路线均为参考，搜索达到上限时仍可能有其他组合。 |
| 更新与反馈 | 手动更新前完全退出助手，解压到新目录。可用 PowerShell 的 `Get-FileHash` 对照发布页的 `SHA256SUMS.txt`。反馈前请按[问题排查指南](docs/问题排查指南.md)隐去个人信息。 |

## 开发者指南

<details>
<summary>本地运行、构建与测试</summary>

在 Windows 上安装 .NET 8 SDK 后，用 PowerShell 执行以下命令。非独立运行包需要 [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) 和 VC++ 2015–2022 x64 Runtime。

```powershell
git clone https://github.com/bingyunhe/hongxue-stronghold-companion.git
cd hongxue-stronghold-companion
dotnet restore HongxueCompanion.sln
dotnet test src/HongxueCompanion.Tests/HongxueCompanion.Tests.csproj -c Release --filter "Category!=LocalScreenshot"
dotnet run --project src/HongxueCompanion.App
```

仓库已包含 JSON 数据、图标和 OCR 模型。开发时可通过环境变量 `ASPASSISTANT_SETTINGS_DIR` 指定独立配置目录。公开测试排除依赖本地私有截图的 `LocalScreenshot` 用例，协作流程见[贡献指南](CONTRIBUTING.md)。

```powershell
# 本地框架依赖版本
dotnet publish src/HongxueCompanion.App/HongxueCompanion.App.csproj -c Release --self-contained false -o publish/local

# Windows x64 独立版本
dotnet publish src/HongxueCompanion.App/HongxueCompanion.App.csproj -c Release -r win-x64 --self-contained true -o publish/win-x64
```

维护者确认版本号和完整发布文案后，再推送以 `v` 开头的版本标签，触发 [发布工作流](.github/workflows/release.yml) 生成便携包、许可证与校验文件。

</details>

<details>
<summary>更新游戏数据与项目结构</summary>

### 更新游戏数据

从仓库根目录执行以下命令，进入 `data/` 后运行[数据更新脚本](data/fetch_spdatabase.py)。

脚本使用 Python 3.10+；处理图片需要 Pillow。

```powershell
python -m pip install Pillow
cd data
# 只更新本赛季干员、装备、盟约，保留首领和敌人数据
python fetch_spdatabase.py --skip-bosses --skip-enemies
```

已有图标会保留，只下载缺失图标。大量下载可能耗时，建议在游戏空闲时运行。

盟约图标（`data/icons/covenants/`）来自 PRTS 的“卫戍协议：盟约_icon_*Ship”系列。首字母索引随 `data/search_keys.json` 提供；更新数据后可用 `data/build_search_keys.py` 重建（该维护脚本需要 pypinyin，正常构建和运行无需安装）。

| 命令 | 功能 |
| --- | --- |
| `python fetch_spdatabase.py --skip-bosses --skip-enemies` | 更新当前干员、装备和盟约数据 |
| `python fetch_spdatabase.py --download-skins` | 下载皮肤头像并重建映射 |
| `python fetch_spdatabase.py --apply-mask` | 为已有皮肤头像补白色背景 |
| `python fetch_spdatabase.py --skip-icons` | 跳过图标下载 |

数据脚本的输出格式和来源沿用原项目，并增加当前赛季读取逻辑；更新数据不会自动完成识别区域适配。

本回合路线数据可运行 `python data/build_round_routes.py <出怪预览数据块.js> <zh_CN/gamedata> <ArknightsGameData 提交>` 离线重建，输入来源见下方致谢。

### 数据与项目结构

```text
├── data/
│   ├── operators.json           # 干员、盟约与词条
│   ├── equipment.json           # 装备与普通 / 精锐效果
│   ├── covenants.json           # 盟约与核心转职装备映射
│   ├── skin_avatar_map.json     # 皮肤头像到干员名的映射
│   ├── garrison_maps.json       # 站位地图：可部署格、敌人路线、特殊地块与镜头
│   ├── icons/                  # 干员、装备、敌人等图标
│   ├── model/                  # OCR 模型
│   └── fetch_spdatabase.py      # 数据与图片获取脚本
├── HongxueCompanion.sln        # 解决方案
├── src/
│   ├── HongxueCompanion.App/   # WPF 界面
│   ├── HongxueCompanion.Core/  # 业务逻辑与数据层
│   ├── HongxueCompanion.Launcher/ # 便携包启动器
│   └── HongxueCompanion.Tests/ # 数据、视图模型和 WPF 回归测试
├── docs/images/                # 无个人信息的界面截图
├── LICENSE                     # Apache 官方标准 License 2.0 正文
├── LICENSE.upstream            # 保留上游许可原文及版权声明
├── NOTICE                      # 上游与第三方归属
```

个人追踪、阵容、窗口及主题设置存放在本机用户数据目录，不随源码分发。不要把个人配置、未经脱敏的游戏截图、日志、密钥或构建缓存提交到仓库。

</details>

## 代码签名

Free code signing provided by SignPath.io, certificate by SignPath Foundation

[代码签名政策（Code signing policy）](CODE_SIGNING_POLICY.md)

## 致谢

### 上游项目

本项目以 [Moonfair/ASP_Assistant](https://github.com/Moonfair/ASP_Assistant) 的代码与设计为基础，基线提交为 [`93b2ba8`](https://github.com/Moonfair/ASP_Assistant/commit/93b2ba8514f6591a67e4cbf5a6169dee7d065bf6)。感谢 Moonfair 及上游贡献者。本仓库由衍生版本维护者独立发布，保留上游 Apache License 2.0 协议与归属声明。改动范围见各文件头部声明及发布说明。

### 社区贡献者

- 感谢 CarlosDJY（Jiayu Ding）通过 [PR #1](https://github.com/bingyunhe/hongxue-stronghold-companion/pull/1) 及后续贡献提供阵容规划等功能。
- 感谢 [@1213722170](https://github.com/1213722170) 通过 [PR #34](https://github.com/bingyunhe/hongxue-stronghold-companion/pull/34) 提供关闭行为选择与偏好记忆的初始实现。本版本在其基础上统一界面并完善退出流程。
- 感谢 [@k99k5](https://github.com/k99k5) 通过 [PR #27](https://github.com/bingyunhe/hongxue-stronghold-companion/pull/27) 提供自动规划的初始实现。本版本在其基础上进行了功能适配与扩展。

### 数据与算法参考

| 项目 | 用途 |
| --- | --- |
| [CarlosDJY/garrison-rl](https://github.com/CarlosDJY/garrison-rl) | 使用其模拟器离线运行对局，为站位规划和首领战叠层统计提供样本。桌面端内置由样本生成的统计数据。 |
| [StrongholdAssistant](https://github.com/LBEILC/StrongholdAssistant) | 地图编号对照与地面寻路规则参考。 |
| [路标档案馆（卫戍协议出怪预览）](https://www.lubiao.wiki/tools/garrison-spawn-preview) | 感谢授权引用卫戍协议的怪组、出怪口和模板数据。 |
| [PRTS Wiki](https://prts.wiki/) 与 [SPDatabase](https://github.com/Yanstory/SPDatabase) | 游戏数据和图片来源，具体接口保留在数据脚本中。 |
| [ArknightsGameData](https://github.com/Kengxxiao/ArknightsGameData) | 关卡路线编号、检查点和通行数据取自国服游戏数据。 |
| [ArknightsResource](https://github.com/fexli/ArknightsResource) | 干员技能与模组图标来源。 |

## 开源依赖

| 依赖 | 用途与许可 |
| --- | --- |
| [MaaFramework](https://github.com/MaaXYZ/MaaFramework) | OCR、模板与特征匹配。 |
| [ONNX Runtime](https://github.com/microsoft/onnxruntime) | 在本机 CPU 上推理棋盘干员的局部视觉特征，采用 MIT License。 |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | MVVM 基础设施。 |
| [Noto Sans SC](https://fonts.google.com/noto/specimen/Noto+Sans+SC)（子集）、Barlow Semi Condensed、Oswald、Silkscreen | 内置界面字体，采用 SIL Open Font License 1.1，许可文本随字体文件分发。 |
| xUnit、Moq、FluentAssertions | 用于运行测试、模拟对象和编写断言，遵循各自的许可证。 |

## 许可证

本项目的修改部分以 **[Apache License 2.0](LICENSE)** 开源。`LICENSE` 采用 [Apache 官方标准正文](https://www.apache.org/licenses/LICENSE-2.0.txt)；上游仓库原许可文本的部分措辞与标准正文不同，已逐字保留于 [LICENSE.upstream](LICENSE.upstream)，其中的原始版权声明及上游许可条件继续保留。

分发源码或构建产物时，请一并保留 `LICENSE`、`LICENSE.upstream`、`NOTICE` 以及相关文件中的版权和变更声明。

软件许可证不改变《明日方舟》游戏数据、名称、图像和其他第三方资源的权利归属；各依赖遵循其各自的许可证。本项目仅供学习和个人使用，与 Hypergryph / 鹰角网络无关。
