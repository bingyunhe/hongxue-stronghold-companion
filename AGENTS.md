# AI 编程代理指南

本文件面向协助本仓库开发的 AI 编程代理，人类贡献者的工作流程见 [CONTRIBUTING.md](CONTRIBUTING.md) 与 [docs/开发者文档.md](docs/开发者文档.md)。

## 项目模块速查

- `src/HongxueCompanion.Core` 负责数据读取、识别、对局状态和视图模型。
- `src/HongxueCompanion.App` 负责 WPF 界面和应用启动。
- `src/HongxueCompanion.CaptureHelper` 独立采集旁路事件，`src/HongxueCompanion.Launcher` 从发布包启动主程序。
- `src/HongxueCompanion.Tests` 包含逻辑、识别和界面测试。
- `data/` 存放游戏数据、图标、模型和生成脚本，`tools/` 提供主题生成、模板制作和样本回放工具。

按问题查找具体入口，见 [docs/开发者文档.md](docs/开发者文档.md)。

## 必须遵守的工程不变量

### 并发、识别与模拟点击

- `OcrScannerService` 的共享对局状态统一由 `_runLock` 保护。锁内取快照，锁外执行耗时的 OCR 和 I/O。
- 在 `await` 前记录 `RunRevision` 和 `CaptureRevision`，恢复后在回写前复验两者。任一版本过期就丢弃结果。
- 用 `DualSourceFusion` 合并有效旁路快照，由 `RecognitionArbitration` 按能力仲裁。按能力去重记录 `[RecognitionSource]` 来源日志。
- 商店接管、关店、视觉兜底和结果丢弃由 `PassiveShopPolicy` 决定。**严禁将旁路数据回灌纯视觉追踪器。**
- 打开敌人面板、录入对局信息等高风险模拟点击前，必须复验当前对局和采集版本，用同帧视觉证据核实界面和目标。仅有旁路数据、历史帧或目标不明时禁止点击。

### WPF、测试与隐私

- 修改 UI 或外观前先阅读并遵循 [UI 设计规范](docs/UI设计规范.md)，按文末清单验收。
- 通过 `DynamicResource` 复用主题画刷。切换明暗主题时，检查已打开的窗口是否同步更新。
- WPF 单测窗体控制在 800×600 以内，按实际客户区尺寸断言。CI 桌面可能只有 1024×768。
- 依赖未公开截图的测试必须标记 `[Trait("Category", "LocalScreenshot")]`。严禁删除已有断言。
- 新增本机诊断文件或坏档文件时，同步核对 `ProfileLayout` 与 `ConfigurationArchive`，避免这些文件混入可分享的配置包。
- 严禁提交私有游戏原图、构建产物、个人配置、凭证或含个人路径的未脱敏日志。

### 许可与操作边界

- 本项目采用 Apache-2.0，禁止引入 GPL 等传染性许可代码。
- 未经维护者明确要求，不得修改 `README.md`、`README.en.md`、`CODE_SIGNING_POLICY.md`、`LICENSE`、`LICENSE.upstream`、`NOTICE` 及版权归属声明。
- `.github/workflows/*.yml` 中所有外部 `uses:` 必须锁定到完整的 40 位提交 SHA，并保留 `# <tag>` 注释。
- 禁止通过脚本强行启动或停止用户的助手或游戏进程。

## 常用验证命令

在仓库根目录用 PowerShell 执行。将 `<目标类或命名空间>` 替换为筛选表达式，如 `FullyQualifiedName~HongxueCompanion.Tests.Models.`。

```powershell
dotnet test src/HongxueCompanion.Tests/HongxueCompanion.Tests.csproj -c Release --filter "<目标类或命名空间>&Category!=LocalScreenshot"
python -B -m unittest discover -s data/tests -p "test_*.py"
python -B .github/scripts/check_public_screenshot_fixtures.py src/HongxueCompanion.Tests
python -B .github/scripts/check_release_readiness.py --static-only
```

试运行前，先在当前终端将设置目录指向独立的临时目录，避免影响用户的阵容和追踪记录。

```powershell
$env:ASPASSISTANT_SETTINGS_DIR = Join-Path $env:TEMP 'hongxue-companion-dev-settings'
```

## 改动范围与验证汇报

- 每次改动聚焦单一主题，避免无关的批量格式化。
- 分别说明已执行的单测、模拟输入和仓库样图验证，列出未验证的私有截图与实机场景。绝不将未跑的检查标为通过。
