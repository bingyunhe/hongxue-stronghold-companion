# 棋盘小人模板复现

用 Windows x64 的 PowerShell 在源码根目录执行。已验证 Python 3.11.5 和 Node.js 24.22.0。原始资源、运行时依赖和透明渲染帧都必须放在源码树外。请将 `$cache` 改为源码仓库目录之外的缓存绝对路径。

```powershell
$cache = 'C:/work/spine-templates-cache'
New-Item -ItemType Directory -Force -Path "$cache/native-runtime" | Out-Null
Copy-Item tools/field-spine-runtime/package.json,tools/field-spine-runtime/package-lock.json "$cache/native-runtime"
py -3.11 -m pip install --target "$cache/python-deps" UnityPy==1.25.4 Pillow==13.0.0
npm ci --prefix "$cache/native-runtime"
py -3.11 -X utf8 tools/build_spine_field_templates.py --cache "$cache" --output data/template
```

生成器使用本机 `http://127.0.0.1:7897` 完成 GitHub 和资源下载请求。指定 `--names 镜匠 截云 诗怀雅` 生成校准子集时，`--output` 只能指向独立验收目录，禁止覆盖仓库的 `data/template` 或 `--data` 指定目录下的 `template`。独立调用 `tools/compile_field_poses.py` 也禁止用子集覆盖仓库的 `data/template`，写入前会核对完整有效名单和每名干员的阶级。

`--prepare-only` 生成映射和资源核验清单，便于先查皮肤缺口。更新版本时同步修改固定提交、表文件 SHA256、客户端版本和清单 SHA256，并核对两处皮肤特例。新版准备阶段可按内容复用缓存里的相同 Spine 文件和资源包。

## 固定来源

| 用途 | 固定版本与核验 |
| --- | --- |
| 战斗 `.skel` 和 `.atlas` | `ArknightsAssets/ArknightsAssets2` 的 `cn` 提交 `0a03f239bfc3494137a7a6627c306e03a1775e19`。按 `assets/dyn/battle/prefabs` 中的 Git blob 与 Unity 预制体内二进制内容做交叉校验。 [固定源码](https://github.com/ArknightsAssets/ArknightsAssets2/tree/0a03f239bfc3494137a7a6627c306e03a1775e19/assets/dyn/battle/prefabs) |
| 干员与皮肤映射 | `Kengxxiao/ArknightsGameData@9a71210244df6a1db918b9637a43418c4727a5fd` 的 `zh_CN` 干员表、皮肤表。文件 SHA256 固定在生成脚本中。 [固定数据](https://github.com/Kengxxiao/ArknightsGameData/tree/9a71210244df6a1db918b9637a43418c4727a5fd/zh_CN/gamedata/excel) |
| 战斗 `Texture2D` | 同版本国服 Android 官方资源 `26-11-27-15-06-12-14016618`。清单 SHA256 `90b057306537d43bfbda48d8616a071e04453ca00412c9e63d6110065bb416bb`。每个解出的 `.ab` 按清单 MD5 校验，外层下载包的 SHA256 记录在 `full/bundles.json`。 |
| 镜匠、截云头像 | `yuanyan3060/ArknightsGameResource@74bff017962d60be0f711dae8bd97b2e14fbd807`，使用 `avatar/char_4169_caledo.png` 与 `avatar/char_4078_bdhkgt.png`。 [固定头像目录](https://github.com/yuanyan3060/ArknightsGameResource/tree/74bff017962d60be0f711dae8bd97b2e14fbd807/avatar) |

固定的 GitHub 提交缺少下列两款皮肤的完整战斗模型。生成器从同版官方包读取这两款的 `.skel`、`.atlas` 和纹理。

| 皮肤 | `.ab` 文件 | 外层下载包 SHA256 |
| --- | --- | --- |
| 赫拉格 `char_188_helage_snow#9` | `skinpack/char_188_helage.ab` | `fb06e18786ef0817cf63c669f91132f6bdb4cc4185caf0d36b8cc9c5fb4b8db0` |
| 吉星 `char_4203_kichi_epoque#61` | `skinpack/char_4203_kichi.ab` | `d18ab7a168b3d1469ff5bc747ed76ee514d3c07fa2c8089eeb4bc45dbc66d8f3` |

UnityPy 1.25.4 及其依赖仅安装在缓存中。国服 Unity 包中标记为 `LZHAM` 的 LZ4AK 块先转换令牌半字节和匹配偏移的字节序，再交给标准 LZ4 解压。转换核对了固定版本的 [Ark-Unpacker 块格式](https://github.com/isHarryh/Ark-Unpacker/blob/bb02d5e2c56eec478deb377a9691bbeca9753719/src/lz4ak/Block.py)，解包结果再核对官方清单和固定 Git blob。

## 姿态与采样

- 当前池 144 名和自选池 76 名共 220 名干员，分别从 `data/operators.json` 与 `data/custom_operators.json` 取得。按 `isRotatedOut` 跳过轮替干员。阿米娅的三个职业共用显示名。`“暴躁铁皮”`（`char_618_acrbot`）、`盟约·辅助干员`（`char_616_pithst`）以及八名带 `（卫戍协议）` 标记的自选干员使用各自的战斗模型。`full/roster.json` 记录 51 个关联召唤物 ID，`full/summon-skins.json` 记录 52 款干员皮肤的召唤物换皮关系。召唤物沿用应用的占用判断。
- 国服客户端贴图含独立 Alpha 页时合并 Alpha；单页纹理按原始预乘颜色处理。Canvas 使用锁定的 Pixi Spine 3.8 运行时，以骨骼坐标原点为脚底锚点，按 `0.5` 像素／骨骼单位渲染透明帧。默认模型取 `Idle` 周期的四个等距相位，其他皮肤取起始相位，保留正面和可用的背面模型。
- 编译按 `pixels_per_unit = 0.25` 缩放，再按同一脚底锚点取 `33×39` 的 FSH1 稠密网格与 HSF1 的稀疏色样。`full/pack-stats.json` 列出每名干员的两种姿态数。代表姿态与旧包对照的遮罩 IoU 中位数均为 `1.0000`，共同采样点的 RGB 平均绝对偏差中位数分别为 `0.0892` 和 `0.0704`（8 位通道）。

The sparse pack also preserves 15 calibration records previously shipped by this project in 615a1ff586a9af8dd8ed7ecc2e78d1285c848142. 编译器只为当前名单中仍有同名、同阶级的干员写入这些色样。
