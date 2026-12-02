# KGrdzz 2.5.0

《野蛮人大作战》对局辅助工具，程序名/窗口标题就叫 **KGrdzz**。C# 宿主（WinForms + WebView2 外壳）读写游戏进程内存，前端是 Vue 3 写的四个页面。
发布形态是**自包含便携版**：解压双击 `KGrdzz.exe` 就能用，不需要装 .NET 运行时。

> 完全免费。作者 QQ **2937875788**，交流群 **982584509**（[点击加群](https://qm.qq.com/q/owlH2aQEUg)）。发现有人拿它倒卖，欢迎来群里说一声。

---

## 快速开始（普通用户）

1. 下载 `KGrdzz-2.5.0-win64-portable.zip`（Releases 里就是最新版）。
2. 解压到**任意普通目录**，比如 `D:\KGrdzz`。别放 `C:\Program Files`——那里写不了日志。
3. 先开游戏，进大厅或对局，再双击 `KGrdzz.exe`。
4. 顶部状态灯从「未连接」变成「对战中」/「等待对局」后，开始勾开关、改数值。

运行条件：

| 项 | 要求 |
| --- | --- |
| 系统 | Windows 10 1809+ / Windows 11，64 位 |
| 运行时 | 不需要（已自包含） |
| WebView2 | Windows 11 自带；旧 Win10 若提示缺失，工具会给出微软官方下载页 |
| 权限 | 游戏若是管理员启动，工具也要右键「以管理员身份运行」，否则读不到内存 |

### 打不开 / 双击没反应？

双击目录里的 **`诊断.bat`**。它会生成 `logs\diag-report.txt` 并自动用记事本打开，把这个文件整个发给作者就行——
里面已经写好了系统版本、文件是否齐全、WebView2 能不能用、杀软有没有拦截过、系统崩溃事件和程序自己的日志。
不用你描述现象，一眼能定位。命令行里跑 `KGrdzz.exe --diag` 效果一样（不开窗口）。

## 功能速查

| 页面 | 功能 |
| --- | --- |
| **功能1** | 数值与开关：锁定体力、僵尸跳、凝固空气、快刀、V键瞬移、道具无间隔、无限选BUFF；自定义添加道具、技能槽位档数、碰撞体积 |
| **玩家控制** | 列出本局所有玩家（含人机标记），支持技能档位、死亡保持、立即复活、吸人 |
| **BUFF 编排** | 拖拽排 BUFF 队列，多套方案保存，一键按顺序自动选取 |
| **设置** | 缩放尺寸、连接信息、日志目录、作者与群 |
| 全局热键 | `V` 瞬移（需先开启「V键瞬移」开关）；拖动顶部空白处可移动窗口 |

## 仓库结构

```
app/          宿主：GameMemory（内存读写/代码补丁）、Bridge（本地 HTTP+WS）、
              Guard（签名与反调试校验）、Headless（无界面自检）、UI 壳
webapp/       前端源码（Vue 3 + Vite）：四个页面、store、动效
web/          前端构建产物（不入库，build.ps1 生成）
data/         运行期配置表：buff_catalog.csv 技能表、modes.json 对局模式、player_model_names.json 角色模型
icons/        技能图标（不入库）
tools/        逆向取表 / 注入探针 / 图标脚本（Python）
docs/         逆向报告、内存偏移表、方案文档、加固说明
signing/      发行签名密钥与脚本（私钥不入库）
work/         勘察现场、脚本、日志、中间产物（不入库）
build.ps1     一键构建；build.bat 是双击入口
pack.ps1      打包便携版 zip（构建 + 签名 + 校验）
诊断.bat       用户侧诊断入口（纯 ASCII 薄壳，双击即用）
diag.ps1      诊断逻辑（UTF-8 BOM；采集环境、完整性、杀软、崩溃事件）
app/Diag.cs   宿主内诊断：日志落盘、全局异常兜底、--diag 报告
```

## 从源码构建

前置：.NET SDK 9、Node 18+（`npm` 走 PowerShell 被 ExecutionPolicy 拦时用 `npm.cmd`）。

```powershell
.\build.bat              # 自包含（118MB，免运行时），输出 dist\KGrdzz
.\build.ps1 -Framework   # 框架依赖（约 2MB，用户需装 .NET 9 Desktop Runtime）
.\build.ps1 -Dest D:\x   # 指定输出目录
```

脚本会自己读 `app/KGrdzz.csproj` 的 `<Version>` 和 `webapp/package.json` 的 `version`，
两边不一致直接报错，不允许版本漂移；构建完在 `dist\KGrdzz` 里校验 exe / WebView2 dll / web / data 是否齐全。

> 所有 `.ps1` 与 `.csproj` 都必须是 **UTF-8 带 BOM**。Windows PowerShell 5.1 读无 BOM 的 UTF-8 会按 GBK 解，
> 中文注释直接把 MSBuild 弄崩。改完脚本记得保住 BOM。

## 打包发布

```powershell
.\pack.ps1     # → release\KGrdzz-<ver>-win64-portable.zip，并打印 SHA256
```

`pack.ps1` 依次做：构建 → 拷 `使用说明.txt` / `诊断.bat` / `diag.ps1` → 删 `work/`、`logs/` → 生成签名清单并验签 →
宿主自检 `--selftest guard` → 压缩。没有私钥时仍能出包，只是那份包会被宿主认作「非官方构建」并挂水印。

## 加固（防盗版 / 防二改）

三层，全部本地完成、不联网，详见 [docs/加固说明.md](docs/加固说明.md)：

1. **签名清单**：`integrity.json` 由发行私钥 RSA-2048 签名，宿主内置公钥验签 + 逐文件比对 SHA256。改一个字节就起不来。
2. **反调试**：调试器附加、dnSpy / x64dbg / IDA / Cheat Engine 之类的进程在跑，就不启动。
3. **品牌水印**：非官方构建（自行编译、删掉签名清单）会在页面右下角挂一条**从宿主注入**的水印，前端删不掉。

## 排错与日志

| 位置 | 内容 |
| --- | --- |
| `logs\KGrdzz.log` | 运行日志。启动横幅（exe/root/cwd/args/系统/CLR/管理员/会话/日志目录）、Guard 判定、各阶段进度、异常栈 |
| `logs\KGrdzz.log.1` / `.2` | 轮转备份，单份 2MB 上限，只留最近三份 |
| `logs\diag-report.txt` | `诊断.bat` 生成的完整环境报告，反馈问题发这个 |
| `%TEMP%\KGrdzz-logs\` | 程序目录不可写时（例如装在 `C:\Program Files`）的日志回退位置，报告里会标注 |

设计要点：

- `Diag.Init()` 先做**写删探针**确认真能写，才把日志目录定下来，装到只读目录也不会静默丢日志。
- `Diag.Hook()` 挂 `AppDomain.UnhandledException` / `Application.ThreadException` / `TaskScheduler.UnobservedTaskException`，
  启动期任何异常都会写盘并弹窗（弹窗里有「是」按钮直接打开日志目录），不会再出现「点了没反应」。
- 热键类高频日志（`热键V`）落盘限流 2 秒一条，界面上的日志列表不受影响。

## 文档索引

- [docs/内存偏移.md](docs/内存偏移.md) — BattleManager / Entity / 技能槽位的全部偏移
- [docs/加固说明.md](docs/加固说明.md) — 签名与校验机制、密钥管理、发行流程
- [docs/方案2-秒结算-已验证.md](docs/方案2-秒结算-已验证.md)、[docs/自定义BUFF实现思路.md](docs/自定义BUFF实现思路.md)、[docs/无限选BUFF与lua脚本站位对照.md](docs/无限选BUFF与lua脚本站位对照.md) — 功能原理
- [docs/RECON.md](docs/RECON.md)、[docs/HANDOFF.md](docs/HANDOFF.md) — 勘察记录与交接
- [docs/work-目录说明.md](docs/work-目录说明.md) — `work/` 里都是些什么

## 声明

工具仅用于本人客户端的学习与调试。**完全免费，禁止倒卖**；二改后重新分发请自行承担后果——本仓库的签名机制会让它显示为非官方构建。
