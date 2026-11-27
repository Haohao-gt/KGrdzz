# work/ 目录说明

`work/` 是运行期与调试期的临时产物，`.gitignore` 已整体忽略，不进仓库、不进发布包。

## 必须保留

| 路径 | 说明 |
|---|---|
| `buff_catalog.csv` | 技能目录（CFG → 名称 → 分类）。`server.py` 启动时读取，**删了工具起不来**，也不能挪到子目录 |

## 可以随时清空

| 路径 | 内容 | 来源 |
|---|---|---|
| `01_game_extract/` | 游戏资源提取产物：`tables/`（配置表文本，90 份，主产出）、`pngs/`（图集拆图）、`icons_src/`（图标原图）、`plists/`、`cn/`（中文字符串提取结果，2 份为唯一副本）、`frames/`（早期原始帧，2 份）、`jineng*.html`（官网技能页快照） | `tools/` 下脚本产出 |
| `02_scripts/` | 调试期一次性脚本：窗口截图（`cap*.ps1`）、页面点击（`click.py`）、内存探测（`probe.py`、`scan_*.py`、`dump_ent*.py`） | 会话中临时编写 |
| `03_screenshots/` | 按阶段分四个子目录：`final/`（当前 v1.0.0 定稿界面与图标）、`1106_prototype/`（网页原型→C# 宿主）、`1107_ui-iteration/`（界面迭代，含已废弃的三标签版）、`1111_in-game/`（实机取点与内存验证）；`_tmp/` 是 `02_scripts` 调试脚本的默认输出位置 | PrintWindow / headless Chrome |
| `04_logs/` | `server.log`、`srv_err.log`、内存快照 `*.json` | 运行时产生 |
| `05_legacy/` | 早期原型 `野蛮人BUFF工具.exe`、`野蛮人BUFF编排台.exe`（已被 `dist\野蛮人BUFF\WildsBuff.exe` 取代） | 首发前版本 |

## 重建办法

配置表与图标可以从游戏目录重新提取：

```bat
python tools\extract_tables.py
python tools\make_logo.py
```

技能图标整理进 `icons/` 后，`01_game_extract/` 即可删除。
