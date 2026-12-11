# 鸿雪·卫戍助手 v1.11.0

## 新增

- 实况棋盘新增本地视觉模型二阶段兜底识别，显著提升干员识别成功率；模型缺失或异常时自动静默回退至原有匹配。
- 实况棋盘新增「同步干员状态」一键对齐按钮，确认场上与整备区阵容无误后可一键补增新干员并清理已出售干员。

## 修改

- 清理旧版冗余头像资源并优化发布包结构，在引入本地识别模型后整体安装包体积仍净减约 20 MB。
- 优化「截屏录入」放大镜与商店已购空位检测，兼容乌萨斯等不同游戏主题界面。
- 补充「实况棋盘」与「推荐站位」问号提示中的左键操作说明。

## 修复

- 修复森空岛攻略站前端更新后登录状态异常（`not tagName or tagName is not exist`）及同步失效问题。
- 修复新主题下回合敌人面板误判、2–3 敌紧凑面板多余滚动，以及读全后未能自动返回棋盘的问题。
- 修复迁移上游 ASPAssistant 旧版 `tracking.json` 时的启动反序列化崩溃问题。
- 修正图鉴与规划器中阿米娅的卫戍形态（由术师更正为医疗 · 咒愈师 · 慈悲愿景，并正确计入奶位）。

[点击加入 QQ 交流群（1104531618）](https://qm.qq.com/q/x5Z2uPdJRK)

已有 Mirror酱 CDK 可以 [前往 Mirror酱 高速下载](https://mirrorchyan.com/zh/projects?rid=hongxue-stronghold-companion)

## 下载与使用

下载 `hongxue-stronghold-companion-v1.11.0-win-x64.zip`，完整解压后双击根目录的 `HongxueCompanion.exe`。适用于 Windows 10/11 x64，无需另装 .NET。森空岛登录功能使用 Microsoft Edge WebView2 运行时。

v1.10.5 用户可在助手内检查更新，支持增量更新。更新前请完全退出旧版助手，包括托盘中的实例。

下载页提供 `SHA256SUMS.txt` 和 `PACKAGE-MANIFEST.txt`，可核对下载文件及包内版本。
