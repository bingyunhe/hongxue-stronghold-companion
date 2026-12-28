# 代码签名政策（Code signing policy）

Free code signing provided by SignPath.io, certificate by SignPath Foundation

## 责任与审批

仓库维护者 [@bingyunhe](https://github.com/bingyunhe)（Yucheng Jiang）担任提交者（Committer）、审查者（Reviewer）和签名审批人（Approver）。维护者审查外部贡献。只有本仓库受信任的 GitHub Actions [发布工作流](.github/workflows/release.yml) 从源码构建的产物可申请正式签名，每次正式签名都须经维护者在 SignPath 人工批准。

## 签名范围

仅对便携包中的以下六个自研文件执行 Windows Authenticode 签名。第三方依赖与系统运行库不在本项目的签名范围内。

- `HongxueCompanion.exe`
- `app/HongxueCompanion.exe`
- `app/HongxueCompanion.dll`
- `app/HongxueCompanion.Core.dll`
- `app/HongxueCompanion.CaptureHelper.exe`
- `app/HongxueCompanion.CaptureHelper.dll`

## 隐私与联网

除非用户明确操作或启用相应功能，助手不会向外部服务器传输个人数据。阵容、追踪记录和设置保存在本机。联网服务可获知请求来源 IP 等连接信息，服务方对数据的处理适用其各自的隐私政策。

- **森空岛**。浏览攻略时会向森空岛请求内容。用户登录后，战绩同步和攻略发布会向森空岛发送必要的身份验证信息、角色信息或用户选择发布的内容。
- **版本检查**。正式版启动后会自动查询版本，也可在「设置 → 关于」手动检查。助手向 Mirror酱或 GitHub 查询更新，无需上传阵容、战绩或截图。用户配置的 GitHub 访问令牌仅用于 GitHub 版本查询，Mirror酱 CDK 用于加速下载。
- **游戏数据热更新**。默认在启动与后台检查游戏数据更新，可在「设置 → 关于」关闭「启动与后台自动更新游戏数据」。
