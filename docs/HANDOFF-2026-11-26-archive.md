# 交接文档 · 野蛮人BUFF

> 给下一个会话看的。看完这一页就能上手，不用再翻历史。
> 最后更新：2026-11-26 18:40（2.4.0 打包；真实对局验收全部通过：八方向/指定方向吸人、道具无间隔、14 种自定义道具与种类切换、昵称与角色、设置页说明与版本）

---

## 一、这是什么

一个本地桌面工具，配套游戏《野蛮人大作战》（4399 客户端版）：

| 层 | 技术 |
|---|---|
| 宿主窗口 | C# WinForms + WebView2，无边框、自绘标题栏、PerMonitorV2 高 DPI |
| 前端 | Vue 3.5 + Tailwind 3，构建产物同步进 `web/`，由虚拟主机 `https://wilds.local` 直接从磁盘加载 |
| 后端 | 没有独立后端了：`app/GameMemory.cs` 就是后端，和窗口同一个进程 |
| 通信 | WebView2 `postMessage` 双向通道（`app/Bridge.cs`），不占端口、不走 HTTP |
| 内存访问 | P/Invoke 调 `OpenProcess` / `ReadProcessMemory` / `WriteProcessMemory` |

核心能力：改游戏内数值（血量、移速、攻击距离、分数等）、代码字节补丁（僵尸跳、凝固空气）、三卡技能改写、瞬移、玩家面板与吸人、自定义添加道具、道具无间隔。

---

## 二、环境与路径

```
工具项目   G:\My\野蛮人大作战
游戏安装   C:\Program Files\4399野蛮人大作战
游戏主程序 Bin\Release.win32\Wilds.exe
资源包     packages\final\pc\asset.vfs   (180 MB)
```

- 游戏进程名 `Wilds.exe`，**每次重启 PID 都会变**，必须先 `Get-Process Wilds` 再拿句柄
- 工具只在游戏启动后才能连上；连上后 `game.pid` 才有值
- 窗口固定 **800×600 实际像素**：`AutoScaleMode.None`，`ApplyDpi` 固定 `ClientSize` 以及相同的 `MinimumSize` / `MaximumSize`；系统 DPI 变化后仍重新应用这一尺寸。
- 设置中的组件缩放为75%–150%、每档5%，只修改 WebView2 `ZoomFactor`；100%保留系统DPI的正常渲染，不反向抵消DPI。120DPI下100%的CSS视口为640×480，窗口仍为800×600。
- 当前版本 **2.4.0**：运行目录 `dist/野蛮人BUFF/`（`WildsBuff.exe` FileVersion 2.4.0.0），归档包 `dist/野蛮人BUFF-2.4.0.zip`。2.4.0 的真实对局验收记录见 `work/06_recon/release-2.4.0-validation.md`，本轮打包与完整性证据见 `work/06_recon/release-2.4.0-package.md`。2.3.0 及更早的归档包（`dist/野蛮人BUFF-2.3.0.zip`、`dist/野蛮人BUFF-2.2.0-800x600-verified.zip`、`work/06_recon/fixed-window-package-integrity.json`）保留为历史。
- **打包坑**：`build.bat` 用 Windows PowerShell 5.1 执行 `build.ps1`。脚本无 BOM 时 5.1 按 GBK 解码，`'dist\野蛮人BUFF'` 会变成乱码目录 `dist\閲庤洰浜築UFF`，正常 dist 完全不动、版本号看着像没升。`build.ps1` 必须保持 UTF-8 **带 BOM**（首字节 `EF BB BF`）。
- 最近缩放验证见 `work/06_recon/ui-scale-fixed-window.md`；人物无敌（含原生复活保护免伤/免控）及其研究已由用户取消，不再作为进行中目标或待验收事项，也未作为已验证开关交付。

---

## 三、当前状态

历史实际对局验证范围：分数/倒计时/坐标实时读取、血量锁定、三卡拖拽编排 + 装填、代码补丁幂等重连。本段不代表下列本轮目标已完成真实对局验收。

### 本轮目标与验收状态（2026-11-26 18:40 更新，五项全部真实对局通过）

当前范围为八方向/指定方向及距离吸人、道具无间隔、自定义添加道具、昵称与角色展示/状态遮挡、清理设置及版本验证。人物无敌及其研究已取消；`work/06_recon/release-2.2.0-validation.md` 中复活保护、闪烁与命中伤害的研究/剩余条目属于取消前记录，不再作为当前待办。

证据文件：`work/06_recon/release-2.4.0-validation.md`（本次真机验收）、`acc-2.4.0-*.log`（自检日志）、`work/03_screenshots/acc-2.4.0/`（界面截图）。

| 目标 | 验收结果与证据 |
|---|---|
| 八方向/指定方向及距离吸人 | ✅ `--selftest ring --dist 5`：8 名玩家中位半径全部 5.00，45° 方位桶覆盖 8/8，rc=0。`--selftest pull --layout direction --dir 2 --dist 6`：8/8 名玩家命中 97–100%、误差 0.00；`--dir 6 --dist 3` 同为 97%。指定方向把目标收到同一点，八方向按顺序环绕排开（`acc-2.4.0-ring-five.log`、`acc-2.4.0-pull-dir2-match3.log`、`acc-pull-dir2.log`、`acc-pull-dir6.log`）。 |
| 道具无间隔 | ✅ `--selftest item`：开→`ItemIntervalOn=True`，关→`False`（原始判定已恢复），rc=0。改的是 `GameLogic.dll+0x708DF` 调用点，原字节 `FF D2 0F B6 C0`（`acc-2.4.0-item-interval.log`、`acc-item.log`）。 |
| 自定义添加道具 | ✅ 表已扩到 **14 种**（炸弹/闪电锤/鸡腿/烈酒/气泡/魔王锤/火箭/定时炸弹/鞭炮/传送卷轴/钥匙银/金/紫/阵营小旗），`--selftest items` 14/14 `ready=True`。实机连续切换：炸弹 2 颗 → 火箭 1 支（数量 3/绑定 350130020/类型 5380060）→ 炸弹 1 颗（数量 4/绑定 7010020/类型 180060）→ 火箭 1 支（数量 5/绑定 350130020/类型 5380060），每次只有一个激活类型，旧类型被撤掉；数量在已有堆叠上累加。判据代码见 `app/GameMemory.ItemDispatch.cs:68-73`（带 `previous` 字段）、`:233-240`（成功校验要求 binding 与类型都等于所选种类）。圣水 9230020 无类型状态添加行，仍不列入（`acc-2.4.0-itemswitch.log`、`acc-additem-bomb.log`、`acc-additem-rocket.log`）。 |
| 昵称与角色展示/状态遮挡 | ✅ 9 人局逐名读到昵称与中文角色：T0705317/萨萨塔、BBQ258200850839、提大剑、Thorlak、Iris、Yvonne、润叔照顾你、BBQ129001542636、野蛮人巴巴贱，中文、英文、纯数字昵称都正常，角色落到 `character/babarian/*.c3b` 与中文名；战报页昵称列同源显示，无错行（`acc-2.4.0-read.log`）。 |
| 清理设置及版本验证 | ✅ 运行中宿主「设置」页显示 **v2.4.0**，说明 1 条快捷键（V键瞬移）+ 17 条功能参数，无遗漏错位；「自定义添加道具」说明已从「九种」改为十四种并列全名（`webapp/src/pages/SettingsPage.vue:51`），重建后宿主内一致（截图 `work/03_screenshots/acc-2.4.0/03-设置-版本与道具说明.png`、`04-设置-吸人说明.png`）。 |

补充：`无限选BUFF` 作为开关 `endless_pick` 交付（卡池顶到最高档后每选一手自动回退再出卡，每局上限 40 手，`app/GameMemory.cs:145`、`:1115-1174`）；本局宿主机日志里可见卡池被反复压回第 9 档补满分数。

验收踩过的坑（下次直接照做）：对局结束后 `state` 仍是 2，但钩子入口一次都没被调用，`additem` 会报「对局逻辑处于暂停状态（入口一次都没被调用）」——这是结算页，不是失焦；从 dist 运行时自检日志落在 `dist\野蛮人BUFF\work\04_logs\selftest.log` 且每次重写，验收完要立刻复制归档；`Start-Process` 起宿主会因环境变量字典冲突失败，用 `cmd /c 'start "" "...WildsBuff.exe"'`；客户端窗口不要 MoveWindow 改尺寸，点击前先截图定位并给焦点。

自检靠 `work/04_logs/host.log`（宿主把每个动作和失败原因都写进去，中文，带时间戳）。典型失败行：

```
已锁定「血量」= 10000（每 50ms 回写）
「血量」写入失败（0x1A2B3C4D 不可写）
未定位到本地玩家实体（实体链为空）
未找到特征码 C6 40 04 01 8B 4D D4，游戏版本对不上
```

---

## 四、关键偏移（改代码前先看这里）

### 实体指针链

```
libcocos2d.dll + 0xAAAEEC
  → +0xB4
  → +0x2B8
  → +0x2B4
  → +0x2E4
  = 本地玩家实体 (ent)
```

### 数值字段

| key | 名称 | 偏移 | 基址 | 类型 | 默认锁 |
|---|---|---|---|---|---|
| `score` | 当局分数 | `0x13C` | ent | u32 | 否 |
| `hp` | 血量 | `0x258` | ent | u32 | 是 |
| `hp_max` | 血量上限 | `0x254` | ent | u32 | 否 |
| `pickup` | 拾取范围 | `0x278` | ent | u32 | 是 |
| `item` | 道具数 | `0x1DC` | ent | u32 | 否 |
| `speed` | 移速 | `0x26C` | ent | u32 | 是 |
| `size` | 人物大小 | `0x0A0` | ent | u32 | 否 |
| `atk` | 普攻距离 | `0x274` | ent | u32 | 是 |
| `kills` | 击杀数 | `0x084` | stat | u32 | 是 |
| `combo` | 连击数 | `0x198` | stat | u32 | 是 |
| `posx` | 坐标 X | `0x02C` | pos | f32 | 否 |
| `posy` | 坐标 Y | `0x030` | pos | f32 | 否 |

### 代码字节补丁

```csharp
// app/GameMemory.cs → CodePatch
CODE_PATCH = {
  'zombie': orig C64004018B4DD4 → dock 806804018B4DD4,     // 僵尸跳
  'freeze': orig 558BEC6AFF688D0B → dock C38BEC6AFF688D0B, // 凝固空气
}
```

关掉时按 `orig` 原样写回，不做其它处理。

### 三卡技能改写

角色 `+0x3D4` 是 `CSkillRandom`，`+0x1C` 是当前三张卡的 vector。每卡条目 16 字节 `{配置对象指针, 权重, 名称指针1, 名称指针2}`，配置对象 `+4` 是 9 位配置 ID。装填线程每 80ms 重写一次，卡片 vector 变化（点卡/升级）后自动停止。

---

## 五、构建与运行

```bat
:: 从项目根目录执行；一键构建并同步便携目录
build.bat
dist\野蛮人BUFF\WildsBuff.exe

:: 开发时分步构建，直接运行编译输出
npm.cmd --prefix webapp install
npm.cmd --prefix webapp run build
dotnet build app\WildsBuff.csproj -c Release
app\bin\Release\net9.0-windows\WildsBuff.exe
```

`dotnet build`仅更新编译目录；如运行`dist`下的宿主，使用`build.bat`完成同步，或明确复制完整新产物后再启动。

> **`build.ps1` 必须保持 UTF-8 带 BOM。** `build.bat` 调的是 Windows PowerShell 5.1，5.1 对无 BOM 脚本按 GBK 解码，脚本里的 `'dist\野蛮人BUFF'` 会变成乱码目录 `dist\閲庤洰浜築UFF`，robocopy 全部落到那边，`dist\野蛮人BUFF` 看着像“没更新”（exe 版本号停在旧值）。判断方法：构建日志最后一行显示的同步路径是否可读中文。修复：把 `build.ps1` 存成 UTF-8 with BOM（首字节 `EF BB BF`）。

### 改动的生效条件（重要）

| 改了什么 | 怎么让它生效 |
|---|---|
| `webapp/src/**` | `npm run build` 重新生成 `web/`，宿主持 `?v=<ticks>` 破缓存 |
| `app/Program.cs` | **先关宿主**，再 `dotnet build -c Release`（占用文件会编译失败） |
| `app/GameMemory.cs` / `Bridge.cs` | 同上，一样要先关宿主 |
| `icons/` | 直接替换，刷新页面即可 |

---

## 六、目录导航

```
├─ app/                 C# WebView2 宿主 + 全部后端逻辑
│   ├─ Program.cs       窗口、无边框拖拽、启动渐显、DPI、全局热键
│   ├─ GameMemory.cs    内存层：指针链、读写、锁定线程、补丁、卡池改写（原 server.py 的 Game 类）
│   ├─ GameMemory.Items.cs        道具种类表、类型状态读取、AddItem 入口
│   ├─ GameMemory.ItemDispatch.cs 原生道具调度：注入 stub、control 记录（44 字节）、请求归属与 53950/67E60/550B0 调用
│   ├─ GameMemory.ItemInterval.cs 道具无间隔：GameLogic +0x708DF 调用点改写与还原
│   ├─ GameMemory.ItemSnapshot.cs 道具栏快照
│   ├─ Bridge.cs        postMessage 路由 + 每 200ms 状态推送
│   ├─ SkillDb.cs       技能表（读 work/buff_catalog.csv + icons/）
│   └─ Native.cs        P/Invoke 声明
│   └─ lib/             内置 WebView2 托管库，提交在仓库里，不用 NuGet 还原
├─ build.bat / .ps1     一键构建
├─ webapp/src/
│   ├─ App.vue          外壳：自绘标题栏、页面切换、缩放
│   ├─ store.js         共享 reactive 状态 + api() 桥（postMessage 收发）
│   ├─ pages/BuffPage.vue      三卡技能编排（拖拽/点击填词，纯前端 HTML5 DnD）
│   ├─ pages/ToolsPage.vue     作弊数值面板（功能主体）
│   └─ pages/SettingsPage.vue  设置
├─ web/                 前端构建产物（gitignore）
├─ dist/野蛮人BUFF/      便携版成品（gitignore）：exe + WebView2 三件套 + web/ + icons/ + work/buff_catalog.csv
├─ docs/                设计文档，见下表
├─ tools/               逆向辅助脚本（配置表提取、内存扫描、弹窗补丁）
├─ work/                运行数据与研究产物（含运行/构建依赖，不可整体清空）
│   ├─ buff_catalog.csv ← 运行期依赖！宿主启动时读，别移别删
│   ├─ 04_logs/host.log ← 宿主运行日志，排障第一现场
│   ├─ 01_game_extract/ 资源包解包产物（91 个配置表 + 3615 个 zblob）
│   ├─ 02_scripts/      调试脚本（48 个 py + 10 个 ps1）
│   ├─ 05_legacy/       退役的 server.py（Python 版后端，仅存档）
│   ├─ backup_asset/    资源包改动前备份
│   └─ 03_screenshots/  截图归档
└─ icons/               技能图标，按配置 ID 命名（gitignore）
```

### docs 索引

| 文件 | 内容 |
|---|---|
| `自定义BUFF实现思路.md` | 三卡改写的完整结构分析、检测边界 |
| `内存偏移.md` | 偏移速查 |
| `方案2-秒结算-已验证.md` | 秒结算机制 |
| `方案2-秒结算-逆向报告.md` | 秒结算的逆向过程 |
| `调研报告-自定义buff.md` | 早期调研 |
| `work-目录说明.md` | work 各子目录用途 |

---

## 七、已知限制（别重复踩）

1. **真人局会被踢**：服务端/主机校验技能 ID 与结算数值。实测人物大小不触发，攻击距离触发。
2. **不能改已拥有槽位**：只能改「下一手卡池」，改缓存数组确认无效。
3. **卡片文字不变**：改写后游戏内显示仍是旧文字，实际发放以工具为准。
4. **自定义地图走 `+0x1304` 分支**，可能不计入排行榜分数。
5. **服务端权威**：所有对局数值由服务端模拟，本地改写只影响本地表现。

### 改代码时的约束

- **只有一个窗口**：独立的「秒结算」窗口不能退化回主窗口内嵌
- 占位「功能三」及其子项已删除，不要再加回来
- 「秒赢第一」已删除；只读的 `leader` 保留
- `game.connected` 语义是「已定位角色」，`game.pid` 是「已连接进程」——**两个标签不能混**
- 分数写入只能有一条路径：`libcocos2d.dll+0xAAAEEC` → `B4 → 2B8 → 2B4 → 2E4 → 13C`，`4 Bytes`，unsigned
- 日志里只能出现一行 `单次写入 … 读回 …`

---

## 八、前端注意事项

- Tailwind 只有 `tailwind.config.js` 里声明过的 token 才会生成 class，**没声明的名字会静默回退成继承色（通常是黑）**
- 三个页面都用 `<style scoped>`。以前是全局样式，`.nrow` 这种同名 class 会互相覆盖（设置页的 `64px 1fr` 把功能1的数值行压成了 64px 列，名字被输入框盖住）
- 800×600固定的是原生窗口实际像素；CSS视口随系统DPI及用户组件缩放改变。120DPI环境下75%/100%/125%/150%分别约为853×640、640×480、512×384、426×320，布局须覆盖这些视口。
- `Program.cs`的窗口尺寸不乘DPI；宿主启动层的绘制尺寸仍按DPI处理。界面使用用户选定的`ZoomFactor`，不要再锁死100%或按DPI反向缩小。
- Windows 原生 `<select>` / `<option>` 下拉会渲染成黑底黑字，**避开原生控件**
- 分层 `opacity`（如 `.btn:disabled{opacity:.45}`）会连带把文字压暗到不可读

---

## 九、上一轮会话做过的事（已收尾，不要重开）

### 大厅聊天违禁词（**已放弃**）

客户端 `asset.vfs` 里有一条 `configdata/config.common.forbiddenwordconfig.txt`，36096 词、496 个单字词条，命中即整条清空。「真的假的」里「真」直接命中，所以发出去就是空白气泡。

把中文词条逐个替换成等长生僻字（`龘`，U+9F98，三字节）可以解除客户端这层，内存里能抓到客户端确实把完整内容打包发出了：

```
\x1a\x0c真的假的 *\x00 @\x00 J; ...
```

**但服务端返回的仍是空白**，说明服务端还有一层过滤，客户端改不动。零宽字符、异体字（眞）都试过，同样被清。

产物：
- `docs/聊天解锁-词库中和.md` — 完整分析
- `work/02_scripts/chat_unlock.py --apply / --revert` — 可复用
- `work/backup_asset/wordlist_stream_orig.bin` — 原始词库流（336158 字节），**不要删**

`asset.vfs` 当前是**原版状态**，没有残留改动。

### 新手教程跳过（**已放弃**）

新号强制进教学图，无法跳过：

- 266 个 `configdata` 里没有任何教程开关
- 教程判定在服务端，改客户端只对当前局有效
- `SendInput`、`PostMessage` 的键盘输入全部被游戏忽略，只有鼠标点击生效
- `pktmon` 抓包被 WiFi WPA2 加密挡住

真要跳过只有 hook `WSASend` 伪造「教程完成」协议，或上硬件 HID，都不在计划内。

---

## 十、下一步可以做什么

按价值排序，供参考：

1. **五项验收已完成**（2026-11-26 18:40，见第三节表格与 `work/06_recon/release-2.4.0-validation.md`）：吸人八方向/指定方向/距离、道具无间隔、14 种自定义道具与种类切换、昵称与角色、设置页版本与说明都已在真实对局/运行宿主里过一遍。下一步不必再重复，直接做下面的整理。
2. **核对现在的 `git diff`** — 工作区有 60 个文件改动未提交（README、HANDOFF、Program.cs、GameMemory*.cs、Bridge.cs、多个 vue、work/06_recon 研究记录），先确认这些改动是不是想要的最终形态，再决定提交还是回滚；`dist/`、`web/` 是构建产物，不进仓库
3. **补图标** — `icons/` 只覆盖了部分技能，未覆盖的显示首字徽章
4. **`work/` 瘦身** — 可按需归档提取资源、截图和一次性脚本；保留运行期依赖 `work/buff_catalog.csv` 与构建期依赖 `work/06_recon/player_model_names.json`（后者以 `EmbeddedResource` 编进程序集，`LogicalName=WildsBuff.PlayerModelNames.json`，缺了会编译失败），不要整体清空。正在进行的调查证据也须保留至验收完成。
5. **自动重连** — 游戏点「开始游戏」会自杀重启进程（PID 变），宿主攥着旧 PID 不会主动重连，得手动点「未连接」或重开宿主。修法：`Bridge.CollectState()` 里发现 `_game.Connected == false` 且 `_game.Pid != 0` 时清掉 pid 并重新 `Connect()`

---

## 十一、一句话总结

工具本体是好的、能用的。两条打野路线（聊天、教程）都被服务端挡死，已经归档，**不要再花时间**。下次要动就动工具本身。

---

## 十二、启动体验（2026-11-15 晚）

这一轮只解决一件事：**打开程序时那一下白闪、以及界面"啪"地跳出来**。

### 12.1 四层接力，逐层把白色挡在下面

白闪不是一处造成的，是四个时刻各露一次，所以四层都要有：

| 时机 | 谁露白 | 现在的做法 |
|---|---|---|
| 窗口刚 ShowWindow、WM_PAINT 还没跑 | WinForms 窗口类背景刷（默认 COLOR_WINDOW = 白） | `SetClassLongPtr(GCLP_HBRBACKGROUND)` 换成 `#0e1114` 的 GDI 刷子，系统自己擦出来的就是深色 |
| WebView2 控制器刚建好、页面还没导航 | WebView2 默认白底 | `web.DefaultBackgroundColor = #0e1114` |
| 页面开始解析、外链 CSS 还没到 | 浏览器默认画布 | `index.html` 里 `html,body` 内联深色底 + `color-scheme: dark` |
| 文档一创建到 CSS 生效之间 | 同上 | `AddScriptToExecuteOnDocumentCreatedAsync` 先把 `documentElement` 刷成深色 |

### 12.2 启动层：自己画，不走 HTML

WebView2 从控制器创建到首帧要 2~4 秒（冷启动更久），这段时间窗口里是**宿主自绘的启动层**：

- 图标 logo 34×34 DIP，取自 `logo.png`（256² 透明底，`g.DrawImage` 等比缩放），与 exe/任务栏同源
- 进度条 104×2 DIP，圆角 1px，轨道 `#1b232c`，进度 `#4d9fe0`
- 心跳 16ms，三段**全部线性**：0→85% 用 1.5s，85→99% 每秒 3.5% 匀速爬，页面就绪后 160ms 补满、220ms 线性淡出
- 计时从 `Shown`（窗口真出现在屏幕上）那一刻算，不是构造函数，否则用户一睁眼就半格

### 12.3 交棒：三处必须错开

踩过三个坑，每个都会让过渡变成硬切：

1. **页面动画会提前跑完** — WebView2 的 `Visible=false` 只管 Win32 那层，页面里的 rAF / CSS transition 照常推进，等窗口真出来时只剩终态。所以 `__bootReveal` 由宿主在 `web.Visible = true` **之后 280ms** 才发，等它先稳定提交几帧。
2. **合成器刚醒来会懒** — 窗口头一百毫秒没有"在动"的东西时，浏览器懒得提交帧，任何过渡都被压成两三次跳变。给启动底挂了一个几乎看不见的 `bootPulse` 脉冲动画，管线一直热着。
3. **rAF 会被节流** — 用 `setInterval(12ms)` + `Date.now()` 算绝对进度，丢帧也不影响轨迹是线性的。实测淡入 334ms，亮度单调上升，没有回跳。

页面侧 `#boot` 遮罩（`z-index: 2147483647`）等宿主信号后自己按时间线性降到 0 再移除；宿主没发信号就 12s 兜底，不会留一块板子盖着。

### 12.4 启动顺带做的两件事

- WebView2 数据目录从 `%TEMP%\wilds_buff_wv2` 挪到 `%LOCALAPPDATA%\WildsBuff\wv2`（临时目录会被清理工具扫，profile 一重建就多等好几秒）
- 关掉组件更新、后台联网、扩展、崩溃上报、首跑引导等一堆 Chromium 启动项，控制器就绪从 5s 降到 1~2s

### 12.5 验证数据（`tools/probe_startup.py`，30ms 一帧抓屏）

一次正常运行的时间线：

```
   780ms  窗口出现，启动层（logo + 进度条）开始
  3383ms  进度条线性淡出（210ms）
  3593ms  纯 #0e1114（WebView2 已显示，页面启动底同色）
  3979ms  界面开始线性渐显
  4313ms  渐显完成
         全程白色像素占比 0.0%，亮色帧 0
```

- `tools/probe_startup.py` — 启动逐帧采样，判定白/蓝异常帧，输出时间线拼图
- `tools/probe_close.py` — 关闭逐帧采样，确认窗口不会闪到左上角（实测 186 次采样，位置/尺寸变化 0 次，进程正常退出）
- `work/03_screenshots/final/启动渐显.png` — 3979/4030/4098/4180/4230ms 五帧并排，能直接看出是渐显不是硬切

### 12.6 改过的文件

- `app/Program.cs` — 窗口类背景刷、WebView2 环境参数、启动层绘制、`FinishBoot` 的 280ms 交棒
- `webapp/index.html` — 内联深色底、`#boot` 遮罩、`bootPulse` 热身、按绝对时间插值的 `__bootReveal`
- `tools/probe_startup.py`、`tools/probe_close.py` — 新增，都是只读采样，不改程序

---

## 十三、图标统一（2026-11-17）

### 13.1 来源

全项目图标统一取自桌面 `KGrdzz.exe` 内嵌的图标（维京人头像，9 个尺寸：256/128/96/72/64/48/32/24/16）。

提取工具 `tools/extract_icon.py` 直接读 PE 的 `RT_GROUP_ICON(14)` + `RT_ICON(3)` 资源重组回 `.ico`。Windows 自带的 `ExtractIconEx` 只肯给 32×32，右键"属性 → 更改图标"也导不出原始多尺寸，所以只能自己解析资源树。

### 13.2 落点（改图标要同步这 8 处）

| 位置 | 文件 | 谁用 |
|---|---|---|
| exe 文件图标 | `assets/app.ico`（csproj `ApplicationIcon`） | 资源管理器里的 `WildsBuff.exe`，**改完必须重新 `dotnet build`** |
| 任务栏 / Alt+Tab | `app.ico` → `Program.cs:216` `Icon = new Icon(icoPath, 32, 32)` | 进程主窗口图标 |
| 启动层 | `logo.png`（256²）→ `Program.cs:256` 读入，`DrawImage` 绘制 | WebView2 起来前的自绘启动画面 |
| 标题栏 | `webapp/src/assets/logo.svg` | `App.vue` 的 `.tb-logo`，36px |
| 网页兜底 | `webapp/public/logo.png`、`webapp/src/assets/logo.png` | 构建后落到 `web/logo.png` |
| 分发 | `dist/野蛮人BUFF/{app.ico, logo.png, web/logo.png}` | 便携版成品 |

`logo.svg` 不是矢量重绘，是 240² PNG 的 base64 内联（`<image href="data:image/png;base64,…">`）。这样它和 `logo.png` 永远一致，不会出现"矢量版和位图版长得不一样"。

### 13.3 换图标的标准流程

```
python tools\extract_icon.py 源.exe work\_icon\new.ico work\_icon\new.png
# 铺到 13.2 那 8 处，然后
cd webapp && .\node_modules\bin\vite.cmd build
cd ..\app  && dotnet build
# 让资源管理器立刻刷新：ie4uinit.exe -show
```
（`vite` 用 `node_modules\.bin\vite.cmd`，`npx` 会被 PowerShell 执行策略挡。）

### 13.4 踩过的坑

- **`Form.Icon` 只吃一个尺寸**：`new Icon(path, 32, 32)` 就固定 32，125% DPI 下由系统放大。想更锐得在 `DpiChanged` 里自己换尺寸，暂时没做（32 够用）。
- **资源管理器图标缓存**：换 ico 重新编译后，已打开的文件夹窗口仍显示旧图标。`SHChangeNotify(SHCNE_ASSOCCHANGED)` + `ie4uinit.exe -show` 能刷，最保险还是关掉那个窗口重开。
- **PE 资源三层不是同一套 ID**：lvl0 是 type（3=图标、14=图标组），lvl1 才是图标序号，lvl2 是语言 ID（2052=简体中文）。一开始把 lvl2 的 2052 当成图标 ID 去查，结果一张都匹配不上 —— 表现为"找到图标组但取不到任何图像数据"。
- **资源树内部记的是相对 `.rsrc` 的偏移**，不是文件绝对偏移。递归时忘了加段基址，`RT_GROUP_ICON` 直接找不到。

