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
更新前请完全退出助手（含托盘图标）。仍在使用旧版 ASPAssistant.App.exe 的用户请下载完整包解压到新目录启动。

4. 快捷键与问题排查
可在「设置 → 按键」配置截屏录入、识别小怪、显示/隐藏助手及攻略浮窗显隐快捷键。
遇到问题可先参考同目录的《问题排查指南.md》，也可从「设置 → 关于 → 反馈与诊断」导出反馈包。
QQ 反馈群 1104531618（https://qm.qq.com/q/x5Z2uPdJRK）
GitHub Issues：https://github.com/bingyunhe/hongxue-stronghold-companion/issues
许可与第三方归属见 licenses 文件夹。
"@ | Set-Content -LiteralPath (Join-Path $root '使用说明.txt') -Encoding utf8BOM
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../../docs/问题排查指南.md') -Destination (Join-Path $root '问题排查指南.md')
