# tools/ 脚本索引

逆向阶段的一次性辅助脚本，**不是运行期依赖**——工具本体（`server.py` + `WildsBuff.exe`）不需要它们。

## 环境

- Python 3.13，第三方库：`pefile`、`capstone`、`numpy`、`Pillow`
- 需**管理员权限**（`OpenProcess` 读游戏进程内存）
- 工作目录固定为项目根（脚本里写的是相对 `work/` 的路径）
- 游戏路径硬编码为 `C:\Program Files\4399野蛮人大作战\`，版本不同需自行改

## 主目录

| 脚本 | 用法 | 作用 | 产物 |
|---|---|---|---|
| `extract_tables.py` | `python tools\extract_tables.py` | 扫 `asset.vfs` 里的 zlib 块，捞可读配置表 | `work/01_game_extract/tables/tbl_*.txt` + `_manifest.json` |
| `make_logo.py` | `python tools\make_logo.py` | 生成任务栏 ICO 与窗口 LOGO | `assets/app.ico`、`assets/logo.png`、`work/03_screenshots/final/logo32_preview.png` |
| `pe_xref.py` | `python tools\pe_xref.py <GameLogic.dll>` | 定位「Error:Buff id %d error」等字符串及其交叉引用 | stdout |
| `find_msgbox.py` | `python tools\find_msgbox.py` | 反汇编找 `MessageBoxA` 调用点 | stdout（弹窗 VA） |
| `patch_popup.py` | `python tools\patch_popup.py <PID>` / `--restore <PID>` | 运行期抹掉调试弹窗调用 | 改进程内存，可 `--restore` 还原 |
| `memscan.py` | `python tools\memscan.py <PID> <值1> [值2 ...]` | 全内存搜 32 位整数，标注所属模块 | stdout |
| `memdump.py` | `python tools\memdump.py <PID> <十六进制地址> [长度]` | 十六进制 + 整数双栏 dump | stdout |
| `clusters.py` | `python tools\clusters.py <PID> [间隔]` | 用 `buff_catalog.csv` 的技能 ID 找密集簇（定位卡池数组） | stdout |

## research/

早期研究路线：先想抓协议，后来改成直接改内存，这些脚本保留了当时的探索。

### 槽位定位

| 脚本 | 用法 | 作用 |
|---|---|---|
| `find_owned.py` | `python tools\research\find_owned.py` | 用两个已知已拥有技能反查技能槽数组 |
| `find_slots.py` | `python tools\research\find_slots.py [CFG]` | 列出某配置对象的所有引用簇 |
| `scan_owned.py` | `python tools\research\scan_owned.py` | 扫角色对象里的技能配置指针，未知 CFG 也打印 |
| `snapshot_refs.py` | `python tools\research\snapshot_refs.py [CFG] before\|after` | 差分记录引用位置（选卡前后对比定槽位） |
| `test_slot.py` | `python tools\research\test_slot.py` / `restore` | 试验：把槽位里的「吸血」换成「磁铁5级」，可还原 |

### 协议抓包（已放弃）

这些 hook 脚本都走同一套模式：`hook` 注入并开始记录 → 进对局打一会 → `poll` 读缓冲 → `restore` 卸载。

| 脚本 | 挂的目标 | 状态文件 |
|---|---|---|
| `hook_cocos.py` | `msc.dll!send` | `work/04_logs/hook_cocos_state.json` |
| `hook_send.py` | `msc.dll!send`（另一版偏移） | `work/04_logs/hook_send_state.json` |
| `hook_sendto.py` | `libtms.dll!sendto`（UDP 战斗包） | `work/04_logs/hook_sendto_state.json` |
| `hook_udp.py` | `Wilds.exe!WSASendTo` | `work/04_logs/hook_udp_state.json` |
| `hook_ws.py` | `websockets.dll!send` | `work/04_logs/hook_ws_state.json` |
| `hook_wsasend.py` | `libtms.dll!WSASend` | `work/04_logs/hook_wsasend_state.json` |

结论：战斗数据是二进制 UDP，字段无符号表，改协议不如直接改内存，这条线停在这里。

### 动态探针

| 脚本 | 用法 | 作用 |
|---|---|---|
| `probe.py` | `python tools\research\probe.py inject\|poll\|arm\|disarm\|check\|restore` | Hook `GameLogic!0x1004CCC0` 捕获 `CSkillRandom` 状态 |
| `probe_log.py` | `python tools\research\probe_log.py` | 后台持续把探针数据写 `probe_log.txt` |

## 注意

- 脚本里凡是读写 `work/` 的路径都已按当前目录结构对齐（`01_game_extract` / `03_screenshots` / `04_logs`）
- `work/buff_catalog.csv` 被 `clusters.py`、`find_slots.py`、`scan_owned.py` 读取，别删
- 这些都是研究记录，不保证对新版本游戏仍然可用
