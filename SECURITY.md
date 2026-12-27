# 安全政策

如果发现鸿雪·卫戍助手可能泄露数据、越权操作或执行不受信任的代码，请私下报告。**修复前，请勿在公开 Issue、PR、Discussions 或 QQ 群披露漏洞细节。**

## 如何私密报告

在仓库的 [Security → Advisories](https://github.com/bingyunhe/hongxue-stronghold-companion/security/advisories) 页面选择 **Report a vulnerability**，通过 GitHub 的私密漏洞报告功能提交。若看不到该按钮，请在 [Discussions](https://github.com/bingyunhe/hongxue-stronghold-companion/discussions) 中仅请 @bingyunhe 开启私密报告入口，待入口可用后再提交详情。

请说明助手版本、Windows 版本、触发条件、最短复现步骤，以及可能受影响的用户、数据或权限。能用虚构数据复现时，请提供最小示例。

即使私下报告，也请勿附带真实凭据、完整配置、导入前备份或未脱敏的日志和截图。请隐去账号、个人路径及链接中的敏感参数。

## 报告范围

以下是重点关注的场景，其他安全问题也欢迎报告。

- **旁路采集**：`HongxueCompanion.CaptureHelper` 以管理员权限进行 ETW 采集时越权读取数据，或其他进程通过命名管道冒用身份、伪造事件。
- **森空岛登录**：凭据在本地加密保存时意外泄露，或日志、反馈包脱敏遗漏。
- **便携包自动更新**：下载包绕过 SHA-256 校验，或解压、替换、回滚时写入安装目录以外的非预期位置。
- **配置导入导出**：导入配置包时覆盖无关文件，或导出可分享配置时夹带私密代理、登录凭据等敏感信息。

## 支持版本与响应

优先处理影响[最新正式版](https://github.com/bingyunhe/hongxue-stronghold-companion/releases/latest)和 `main` 分支的问题。如果在旧版发现问题，请尽量在最新版复核。维护者不承诺为旧版单独提供安全补丁。

本项目由个人利用业余时间维护。维护者会根据影响范围和严重程度安排核实与修复，并与报告者协调披露时间，无法承诺固定的回复或修复期限。
