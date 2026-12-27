[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackageDirectory,
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [Parameter(Mandatory)][ValidatePattern('^(?:[0-9a-f]{7,40}|local)$')][string]$Commit
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $PackageDirectory).Path
$app = (Resolve-Path -LiteralPath (Join-Path $root 'app')).Path
if ([IO.Path]::GetDirectoryName($app) -ne $root) { throw '应用目录必须位于安装根目录下' }
if (-not (Test-Path -LiteralPath (Join-Path $app 'HongxueCompanion.exe') -PathType Leaf)) { throw '主程序缺失' }
if (Test-Path -LiteralPath (Join-Path $root 'HongxueCompanion.exe')) { throw '请使用新的打包目录' }
& (Join-Path $PSScriptRoot 'Build-PortableLauncher.ps1') -OutputPath (Join-Path $root 'HongxueCompanion.exe') -Version $Version -Commit $Commit
if (Test-Path -LiteralPath (Join-Path $app 'licenses')) {
    Move-Item -LiteralPath (Join-Path $app 'licenses') -Destination (Join-Path $root 'licenses')
}
else { New-Item -ItemType Directory -Path (Join-Path $root 'licenses') | Out-Null }
foreach ($name in @('LICENSE','LICENSE.upstream','NOTICE')) {
    Move-Item -LiteralPath (Join-Path $app $name) -Destination (Join-Path $root ('licenses/'+$name))
}
@{ formatVersion=1; executable='app/HongxueCompanion.exe' } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $root 'update-layout.json') -Encoding utf8
@"
鸿雪·卫戍助手 v$Version

1. 启动方式
双击根目录 HongxueCompanion.exe 启动。app 文件夹包含主程序、运行依赖和游戏数据，请完整保留。

2. 配置与数据目录
个人配置默认保存在 %APPDATA%\HongxueCompanion\（按 settings / data / lineups / backups 分层存放，老版本升级后自动无感迁移）。
在「设置 → 关于」可直接点击「打开配置目录」，或导入/导出完整配置、软件配置与阵容配置；准备导入配置后请完全退出并手动重开，下次启动自动应用并保留导入前备份。

3. 在线更新与加速
v1.10.0 及以上版本可在「设置 → 关于」检查更新；如有需要可在关于页填写 Mirror酱 CDK 加速下载，或配置仅用于更新检查与下载的网络代理（留空默认跟随系统代理）。
在线更新按助手提示重启。手动更新前请完全退出助手（含托盘图标）。仍在使用旧版 ASPAssistant.App.exe 的用户请下载完整包解压到新目录启动。
若配置目录与安装目录相同或位于其下，更新会被阻止。请先备份配置并将配置目录迁出安装目录。

4. 导航与战绩
顶部依次是图鉴、追踪、阵容、对局、战绩。在「设置 → 界面 → 导航栏」可用上下箭头调序、隐藏栏位或恢复默认，至少保留一栏。各页可单独调整缩放。
在开局前开启旁路实时监听，「对局」可查看本局禁用、首领与全模式整局波次预知，点击「预看」查看路线。休整期选定悬赏后，悬赏即时同步到对局、地图模拟和本地复盘。在对局或地图模拟中悬浮查看小怪、领袖与悬赏详情。
「设置 → 游戏 → 商店追踪标记」可切换图标或文字，调整标记位置和颜色，按阵容阶段或装备类型添加最多 12 条规则。上方规则优先匹配，可调整顺序并实时预览。
在购买清单为干员开启「持续」后，当前有效阶段内未过期的目标在获取或精锐后仍会标记。自定义阵容可勾选「允许重复干员」，同名合并追踪、只计一人。休整阶段可在地图模拟点击「识别阵容」手动读取。
「战绩」查看卫戍战绩，打开有本地记录的对局，可在「逐回合复盘」查看收支、装备变化和开战站位与路线。已记录朝向的场上干员会显示方向标识。

5. 旁路实时监听
使用 PC 客户端时，打开「反馈与诊断」会暂停后台桌面扫描，关窗后恢复。
「设置 → 游戏 → 旁路实时监听」默认开启，助手取得管理员权限后自动启用，支持 PC 客户端和受支持模拟器的直连及本地回环代理。
悬停在标题栏图钉左侧的指示灯可查看详情。绿灯表示已收到游戏事件，黄灯表示正在启动、等待连接或等待明文数据，红灯表示异常并沿用视觉识别。关闭监听后指示灯隐藏。
若使用雷神等加速器，红灯提示未收到明文数据时，请在加速器中关闭「主机驱动」或切换到路由/虚拟网卡模式（如雷神模式 3）。

6. 快捷键与问题排查
可在「设置 → 按键」配置截屏录入、识别小怪、显示/隐藏助手及攻略浮窗显隐快捷键。
遇到问题可先参考同目录的《问题排查指南.md》，也可从「设置 → 关于 → 反馈与诊断」导出反馈包。
QQ 反馈群 1104531618（https://qm.qq.com/q/x5Z2uPdJRK）
GitHub Issues：https://github.com/bingyunhe/hongxue-stronghold-companion/issues
许可与第三方归属见 licenses 文件夹。
"@ | Set-Content -LiteralPath (Join-Path $root '使用说明.txt') -Encoding utf8BOM
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../../docs/问题排查指南.md') -Destination (Join-Path $root '问题排查指南.md')
