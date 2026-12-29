# Hongxue Stronghold Companion · 游戏数据热更新 / Game data updates

**请勿手动编辑本分支或向此分支提交 PR。** 查看源码、反馈问题或参与贡献，请前往 [main](https://github.com/bingyunhe/hongxue-stronghold-companion/tree/main)。

**Do not edit this branch manually or open pull requests against it.** Visit [main](https://github.com/bingyunhe/hongxue-stronghold-companion/tree/main) for source code, issues and contributions.

`data-channel` 是滚动孤儿分支，由 `.github/workflows/data-hot-update.yml` 自动维护和推送。每次更新都会替换上一份快照。

`data-channel` is a rolling orphan branch. The `.github/workflows/data-hot-update.yml` workflow automatically builds and pushes a new snapshot to replace the previous one.

## 当前版本 / Current version

- `dataVersion` — `2026.12.30.1`
- `minAppVersion` — `1.13.3`
- 受管文件数 / Managed files — 1684

## 目录 / Contents

| 路径 / Path | 说明 | Description |
| --- | --- | --- |
| `data-manifest.json` | 版本、文件校验值与删除清单 | Versions, file checksums and deletions |
| `bundles/data-json.zip` | JSON 数据包 | Bundled JSON data |
| `files/` | 全部受管文件 | All managed files |
| `sync-summary.json` | 本次同步的变更摘要 | Summary of changes in this update |
