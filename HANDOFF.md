# 交接文档 · 野蛮人BUFF（2026-11-27 09:50）

> 给新会话看的。这一页是**当前真相**，看完即可接手。
> 上一版（2.4.0 打包、五项验收）已归档到 `docs/HANDOFF-2026-11-26-archive.md`，历史细节去那里查，不要照它当现状。

---

## 0. 一句话现状

工具能跑、UI 刚重做完一轮（11-26 晚 ~ 11-27 上午），**唯一没闭环的是「无限选BUFF」到底有没有把卡真加到英雄身上**——代码已合并成一个开关并装了 `SelectSkill` 入口钩子，但按用户上一轮实测（当时还是两个开关）「选了不加、也不生效」，合并后**尚未在人机局里复测**。

11-27 上午新增两项，代码与自检都已过、差的只是局内实测：**对局类型提示**（`玩家控制` 页徽标 + 行内「人机」标签，判据 `Hero::getAIType()` = `Entity+0x3D0`）与**技能槽位数量**（`功能1 → 数值修改 → 技能槽位`，改 `SMapInfo::GetMaxSkillNum()` 决定档数，见 2.4）。宿主版本 **2.4.1**。写这份文档时 `Wilds` 已开、停在大厅（`BM=0`，所以对局类型与技能槽位都只能验链路、验不了效果），宿主也开着。

---

## 1. 环境与进程

```
工具项目   G:\My\野蛮人大作战
游戏安装   C:\Program Files\4399野蛮人大作战\Bin\Release.win32\Wilds.exe
资源包     packages\final\pc\asset.vfs（180 MB，原版未改）
开发产物   app\bin\Release\net9.0-windows\WildsBuff.exe
便携产物   dist\野蛮人BUFF\          ← 已过期，见第 5 节
```

- 宿主是 C# WinForms + WebView2；前端 Vue 3.5 构建到 `web/`，由虚拟主机 `https://wilds.local` 从磁盘直读。
- `Wilds.exe` **每次重启 PID 都变**；宿主攥着旧 PID 不会自动重连，要手动点「未连接」重新连。
- 写这份文档时的进程状态：`WildsBuff` 跑在 `app\bin\Release\...`（不是 dist），`Wilds` 未运行 → 界面显示「未连接」。接手时先 `Get-Process Wilds,WildsBuff` 自己确认，别信这个快照。
- 窗口固定 800×600 实际像素（`AutoScaleMode.None`）；缩放只改 WebView2 `ZoomFactor`（75%–150%）。

---

## 2. 本轮（11-26 21:00 → 11-27 09:46）改了什么

### 2.1 C# / 内存层

| 变更 | 位置 | 说明 |
|---|---|---|
| 两个开关并成一个 | `app/GameMemory.cs:140-147`（`SwitchList` 7 项）、`:148` | `endless_pick`（无限选BUFF）取代了原来的 `skill_pick`（真实选卡）：后者从 `SwitchList` 和界面移除，`:814` 保留兼容入口，仍可单独调 |
| 开 = 自动装跳板 | `GameMemory.cs:853` 起 | 开启时调 `SetSkillPick(true)`，关闭时 `SetSkillPick(false)` 并把 `_epPhase` 归零 |
| 等级修改 | `GameMemory.cs:127-128` | `level` → `ent+0x120`、`skilllv` → `ent+0x140`，都是 u32、不锁定、可写；HUD 等级 = `0x140` + 1 |
| 负数战绩 | `GameMemory.cs:133-134` | `deaths` → `stat+0x88`、`assists` → `stat+0x8C`，改成 **i32**；`deaths` 可锁，`assists` 不锁。前端 `neg: true` 允许负数 |
| select 钩子 | `app/GameMemory.SkillPick.cs`（新，23.8K） | 见 2.2 |
| 遗留跳板认领 | `app/GameMemory.StubReclaim.cs`（新，12.8K） | 崩溃/断线后残留的自家 E8 跳板按页内魔数认领，认不出就不覆盖别人的补丁 |
| 自检入口 | `app/Headless.cs` | `--selftest endless [--force 1\|2] [--on 1 --seconds N]`、`stub`、`switch --key ... --on ...`、`items`、`additem`、`read`、`pull`、`ring`、`item`、`stat`、`slots [--want N]`；日志 `work/04_logs/selftest.log`（从 dist 跑会落到 `dist\野蛮人BUFF\work\04_logs\`，每次重写，验收后立刻复制归档） |

### 2.2 无限选BUFF = 出牌 + 落地，两条链路

1. **一直出牌**（`EndlessPickStep`，`GameMemory.cs:1159`，`LockLoop` 每 50ms）
   `maxLv = (BM+0xC8 - BM+0xC4)/4`，`top = maxLv-1`，`freeze = top-1`；`ent+0x140 < top` 时不动，到顶后两段式：
   写 `0x140 = freeze`、`0x3E0 = freeze`、`0x13C = thr[freeze+1]-1` → 120ms 后写 `0x13C = thr[freeze+1]` → 游戏自己判升级、重发三张卡。
   节奏 2s 一手（`_epNext = now + 2000`），每局上限 40 手后自动关（卡池 plan 条目每次 +3，会一直涨）。
   **只能写 `0x140 / 0x13C / 0x3E0` 这三个 int**；碰 `0x3F0` 那个 vector 的指针字段会把卡池写坏（手牌 `cfg:0`），约 5 秒后崩在 `GameLogic.dll+0xC0EA`。

2. **点卡真落地**（`SkillPick`，挂在 `GameLogic.dll+0x4C980` = `SelectSkill` 函数入口）
   入口前 5 字节 `55 8B EC 6A FF` 是干净边界，换成 `E8` 跳本程序跳板。跳板：未启用就补跑 5 字节再回函数体；启用则 `idx = canCount - 3 + cardNo - 1`（钳制到最后一手窗口）→ `plan = canSel[idx]` → `call [logic+0xC82E8]`（getConfigID）→ `ret 4`。
   **不往 `selected` 里 push**，所以卡池级不增长、发牌校验 `pool+0x0C == ent+0x140 - 1` 一直对得上。
   control 块 0x40 字节：`+0` armed、`+4` 落地数、`+8` 最近 cfg、`+12` 卡号、`+16` 失败数、`+20` idx、`+24` 调用数、`+28` 最近 canCount。前端 BUFF 页状态条读这几个数。

解这几条链的完整反汇编核对、lua 对照表都在 `docs/无限选BUFF与lua脚本站位对照.md`（本轮的权威文档）。

### 2.3 前端

| 页面 | 改动 |
|---|---|
| `webapp/src/style.css` | 配色回到深色层级：`--bg #0b0e11`、`--s1 #14181c`、`--s2 #1a1f24`、`--s3 #22282e`、`--input #0a0d0f`、`--edge-strong #333c44`、`--acc #4e8fd0`；`.num` 数字居中（`:439`） |
| `pages/ToolsPage.vue` | 三段结构：小工具（秒结算）→ 开关功能（7 个：锁定体力/僵尸跳/凝固空气/快刀/V键瞬移/道具无间隔/无限选BUFF）→ 数值修改（自定义添加道具 / 数值 / 位移）；删掉常驻说明段与 `placeholder="不改"`，长解释收进 `?` 气泡（`itemTip`） |
| `pages/PlayersPage.vue` | 玩家列表加 **队伍列**（`camp` 1/2/3 色点 + 文字，0/其它=未分队）；行高降到 34px、名字单行、角色/皮肤进 `title`；批量区「吸人 / 死亡保持」+ 数值修改网格；数值框改成实体框（`border 1px --edge-strong` + `bg #0c1013` + 焦点蓝光晕），此前因为透明无边框「隐身」了 |
| `pages/SettingsPage.vue` | 缩放滑块整体自绘：6px 胶囊轨道（`--acc-lo → --acc-hi` 渐变 + 14px 渐隐收尾 + 1px 内高光）、14px 圆钮（悬停 1.12× + 5px 柔光，拖动 0.94×）；说明区 `NOTES` = 1 条快捷键 + 20 条参数，含「熟练度」负数值提示与合并后的「无限选BUFF」描述 |
| `pages/BuffPage.vue` | 状态条接 `pick` 诊断：`已落地 N 手 · 失败 K · 调用 M`；`endless_pick` 打开时自动装填改为循环 |

### 2.4 技能槽位数量（新功能，2026-11-27）

定位：`app/GameMemory.SkillSlots.cs`（新 partial 文件）。它是「数值修改」类功能，UI 就放在**功能1 页面右栏「数值修改」网格**里，`技能档位` 右边那一格：输入框 + `改` 按钮，接管后出现行内 `↺` 还原（不占按钮列宽）。

原理（全部经 capstone 反汇编核对）：
- `RVA 0x47120` = `?GetMaxSkillNum@SMapInfo@@QBEHXZ`，默认 `4`，`IsPVELevelMode()` 为真则 `8`，地图配置里有 `V_I_Value_MaxSkillsCap` 就用它。
- `RVA 0x25300`（`BattleManager` 开局初始化）`for (i = 1; i <= GetMaxSkillNum(); i++)` 把 `cfgId = i*0x2710 + baseCfg` 的阈值压进 `BattleManager+0xC4` 的 vector，查不到配置就 `je` 跳过（调大不崩，只少几档）。
- `RVA 0x4C980` `CSkillRandom::SelectSkill()` 只对 `canSel` 做越界断言，**没有槽位上限判断** —— 上限完全由「等级分数表长度 = `GetMaxSkillNum()`」决定。

两条生效路径：
1. **持久（下一局）**：把函数改成 `mov eax, N; ret`（`B8 imm32 C3`），写前校验前 6 字节 `55 8B EC 6A FF 68`（SEH 序言，后 4 字节是 `push handler`，handler = 基址 + `0xC0AF8`，随 ASLR 变，所以只校验前 6 字节），写后回读；还原只写回这 6 字节，`6..9` 的 handler dword 从没被覆盖过。
2. **本局即时**：等级表是 `std::vector`（`+0xC4/+0xC8/+0xCC`），容量内按末尾步长线性外推写阈值 + 挪 `end`，`want > 容量` 时拒绝越界写、提示重开一局。自愈：`SkillSlotState()` 每 200ms 被状态推送调用，发现 `want > 0 && 补丁不在` 就重打。

自检（不开口子也能验）：

```
app\bin\Release\net9.0-windows\WildsBuff.exe --selftest slots --want 12
```

实测输出（游戏 PID 5156，`GameLogic` 基址 `0x6AAD0000`）：函数头 `55 8B EC 6A FF 68 F8 0A B9 6A` → 应用后 `B8 0C 00 00 00 C3 F8 0A B9 6A` → 还原后回到原样，`rc=0`，游戏未受影响。

---

## 3. 当前未闭环（按优先级）

### 3.1 【最高】无限选BUFF 活体验收 —— 代码齐了，没在局内点过

判据三层，缺一层都不算过：

1. `work/04_logs/host.log` 出现 `无限选BUFF：已回到第 8 档并补满分数，等游戏重新出牌`（说明出牌链路在跑）。
2. BUFF 页状态条 `已落地 N 手` 随点卡增长、`失败` 不涨（说明钩子被调用且解出了 cfg）。
3. 游戏内技能栏真的多出格子 / 点卡后属性真的变（说明 `0x100565C0(entity, cfg, 0, 0)` 真的建了技能）。

分流方法：`--selftest stub` 看跳板字节；界面 `调用 M = 0` → 钩子没在路径上（地址/版本不对）；`调用涨、失败也涨` → 索引越界（`canSel` 条数 < 3）；`落地涨但技能栏不变` → 卡解出来了、游戏内部拒收，下一步要抓 `0x100565C0` 内部对「技能槽数组」的写入（lua 的 `SKILLS()` 冻的就是这一层计数，PC 端还没找到对应地址）。

**用户的口径**（原话）：要的是「一个『无限选buff』功能，开起来就有无限数量技能槽，能无限选、选了真实有效；超出原始数量的槽位不显示也没关系」。所以「显示不了第 10 格」可以接受，「选了属性不变」不行。

### 3.2 对局类型（人机 / 真人）提示 —— 已实现，待人机局/真人局各打一局验证

后端已补齐（2026-11-27）：`BattleSnapshot`（`GameMemory.cs:37`）新增 `MatchType`（`BattleManager+0x50` = `?getMatchType@BattleManager@@QBEHXZ`）、`SingleMode`（`+0x84` = `getSingleMode`）、`ExerciseMode`（`+0x85` = `getExerciseMode`）、`Bots` / `Humans` / `Kind` / `KindText` / `SlotCap`；`PlayerInfo` 新增 `AiType` / `Bot`，来源 `?getAIType@Hero@@` = **`Entity+0x3D0`**（0 = 玩家操控，非 0 = AI 接管）。判据：遍历 `BM+0x14/0x18` 玩家表、跳过自己与 `!IsPlayerModel`，全 AI → 人机局，全真人 → 真人局，混合 → 人机混合，只剩自己 → 单人。

前端：`PlayersPage.vue` 工具条 `.pbar` 里一枚 `mk` 徽标显示「人机局 / 真人局 / 人机混合 / 单人 / 未在对局」，行内 `p.bot` 为真时加「人机」小标签，`title` 里带 `MatchType`、AI/真人计数、单一/练习模式与判据偏移。**怎么验**：人机局、真人局各进一局，看徽标与每行标签对不对；判错就先看状态推送里的 `matchType` / `bots` / `humans` 三个原始值（`{push:"state"}` 里 `battle` 段）。

### 3.3 其它半成品

- **等级修改**（`level`/`skilllv`）：静态接线完成，没活体验证。注意写 `0x140` 会直接改变出卡档位，写大了会和 `EndlessPickStep` 互相打架。
- **负战绩 → 熟练度**：目前只有设置页那句提示（`SettingsPage.vue:63`），结算是否真按负数算属服务端，未验证。
- **秒结算**：偶发 `压了 1.5s 仍停在对战（MatchState=2）`（`host.log` 01:02:23、01:10:49 两条），会主动停手不覆盖，属已知行为。
- **自动重连**：仍未做。`Bridge.CollectState()` 里发现 `Connected == false && Pid != 0` 时清 pid 重连即可。

---

## 4. 构建 / 运行

```bat
:: 全量：前端 build → dotnet build → robocopy 到 dist\野蛮人BUFF
cd /d G:\My\野蛮人大作战
build.bat

:: 开发迭代（推荐，改前端不用等打包）
npm.cmd --prefix webapp run build
dotnet build app\WildsBuff.csproj -c Release
app\bin\Release\net9.0-windows\WildsBuff.exe
```

生效条件：

| 改了什么 | 生效方式 |
|---|---|
| `webapp/src/**` | `npm run build` 重出 `web/`，宿主持 `?v=<ticks>` 破缓存，刷新页面即可 |
| `app/*.cs` | **先关宿主**（占用文件会编译失败）→ `dotnet build -c Release` → 重开 |
| `icons/` | 直接替换，刷新 |

`build.bat` 用 Windows PowerShell 5.1 跑 `build.ps1`，**`build.ps1` 必须保持 UTF-8 带 BOM**，否则中文路径按 GBK 解码成 `dist\閲庤洰浜築UFF`，看着像「没更新」。

---

## 5. 产物状态（注意：dist 是旧的）

| 产物 | 时间 | 含本轮改动？ |
|---|---|---|
| `web/index.html` | 11-27 09:39 | ✅ 最新 UI |
| `app/bin/Release/.../WildsBuff.exe` | 11-26 23:26 | ✅ 含开关合并、SkillPick、等级/战绩 |
| `dist/野蛮人BUFF/WildsBuff.exe` | 11-26 18:12 | ❌ 早于合并 |
| `dist/野蛮人BUFF/web/` | 11-26 18:29 | ❌ 早于 UI 重做 |
| `dist/野蛮人BUFF-2.4.0.zip` | 11-26 18:48 | ❌ 2.4.0 初版 |

交付前必须 `build.bat` 重打包；版本已升 **2.4.1**（`app/WildsBuff.csproj` 的 `Version/AssemblyVersion/FileVersion` 三处）。

---

## 6. 关键偏移 / 补丁速查

### 实体与节点

```
libcocos2d.dll + 0xAAAEEC → +0xB4 → +0x2B8 → +0x2B4 → +0x2E4 = 本地玩家实体 (ent)
GameLogic.dll  + 0xF7010  = BattleManager*（大厅为 0）
GameLogic.dll  + 0xF7248  = 战绩节点 (stat)
ent + 0x10 = 坐标节点 (pos)
BM  + 0x50 = 对局类型（BattleManager::getMatchType 的返回值）
BM  + 0x84 = 单一模式 bool     BM + 0x85 = 练习模式 bool
BM  + 0xC4 / 0xC8 / 0xCC = 等级分数表 begin / end / cap（长度 = 技能档位数）
ent + 0x3D0 = Hero::getAIType()（0 = 真人操控，非 0 = AI 接管）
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
| `level` | 等级 | `0x120` | ent | u32 | 否 |
| `skilllv` | 技能档位（= HUD 等级-1） | `0x140` | ent | u32 | 否 |
| `kills` | 击杀数 | `0x084` | stat | u32 | 是 |
| `deaths` | 死亡数 | `0x088` | stat | **i32** | 是 |
| `assists` | 助攻数 | `0x08C` | stat | **i32** | 否 |
| `combo` | 连击数 | `0x198` | stat | u32 | 是 |
| `posx` / `posy` | 坐标 | `0x02C` / `0x030` | pos | f32 | 否 |

### 代码补丁

```
zombie (僵尸跳)   orig C64004018B4DD4 → dock 806804018B4DD4
freeze (凝固空气) orig 558BEC6AFF688D0B → dock C38BEC6AFF688D0B
item_interval     GameLogic+0x708DF 调用点，orig FF D2 0F B6 C0
skill_pick        GameLogic+0x4C980 入口，orig 55 8B EC 6A FF，换 E8 rel32 → 跳板
skill_slots       GameLogic+0x47120 GetMaxSkillNum 入口，orig 55 8B EC 6A FF 68，
                  换 B8 imm32 C3（mov eax,N; ret）；还原只写回前 6 字节
```

### 三卡 / 卡池

角色 `+0x3D4` = `CSkillRandom`；`+0x1C` = `canSel` vector（每卡 16 字节 `{plan, 权重, 名称1, 名称2}`，plan `+4` 是 9 位配置 ID）；`+0x28` = `selected`；`+0x0C` = 卡池级（= `ent+0x140 - 1`）。

---

## 7. 坑（沿用 + 本轮新增）

1. **先关宿主再 `dotnet build`**，否则 `WildsBuff.exe` 占用、`MSB3026` 复制重试直到失败。
2. `build.ps1` 必须 UTF-8 **BOM**。
3. 三页都是 `<style scoped>`；全局同名 class（`.nrow`）会互相覆盖。
4. 不要用 Windows 原生 `<select>`：WebView2 里渲染成黑底黑字。
5. 分层 `opacity` 会把文字一起压暗。
6. Tailwind 只有 `tailwind.config.js` 声明过的 token 才生成 class。
7. 源码文件写 UTF-8 时注意别被 PowerShell `Get-Content` 的 GBK 默认读法误导（读代码用 read 工具，不要用 `Get-Content` 不带 `-Encoding UTF8`）。
8. `state != 2` 时写操作无效；结算页 `state` 仍是 2 但钩子入口一次都不调，`additem` 会报「对局逻辑处于暂停状态」——那是结算页，不是失焦。
9. 从 `dist` 跑自检时日志落在 `dist\野蛮人BUFF\work\04_logs\selftest.log` 且每次重写。
10. 别改客户端窗口尺寸（`MoveWindow`），点击前先截图定位并给焦点。
11. 真人局会被服务端比对（技能 ID、结算数值、攻击距离历史被踢）；吸人/道具类改的是本地表现。

---

## 8. 目录导航（只列会动的）

```
app/
  Program.cs                 窗口/无边框/DPI/热键/启动层
  GameMemory.cs              内存层主文件：偏移、开关表、锁定线程、EndlessPickStep、CheatState
  GameMemory.SkillPick.cs    SelectSkill 入口钩子 + 跳板 + 诊断 + 换卡
  GameMemory.StubReclaim.cs  遗留跳板认领
  GameMemory.Items.cs        14 种道具表、类型状态
  GameMemory.ItemDispatch.cs 原生道具调度（stub/control/归属）
  GameMemory.ItemInterval.cs 道具无间隔补丁
  GameMemory.ItemSnapshot.cs 道具栏快照
  GameMemory.SkillSlots.cs   技能槽位数量（GetMaxSkillNum 补丁 + 等级表加长）
  Bridge.cs                  postMessage 路由 + 200ms 状态推送
  Headless.cs                --selftest 全部入口
  SkillDb.cs                 技能表（读 work/buff_catalog.csv + icons/）
webapp/src/
  App.vue                    外壳 + 4 个 tab：功能1 / 玩家控制 / BUFF 编排 / 设置
  style.css                  设计 token + 全局控件
  pages/{ToolsPage,PlayersPage,BuffPage,SettingsPage}.vue
web/                         前端构建产物（宿主直读）
dist/野蛮人BUFF/             便携成品（当前过期）
work/02_scripts/             本轮调试脚本（slider_v2.py、players_input_style.py、merge_switches.py…）
work/04_logs/host.log        宿主日志，排障第一现场
docs/无限选BUFF与lua脚本站位对照.md   ← 本轮权威 RE 文档
docs/HANDOFF-2026-11-26-archive.md   上一版交接（2.4.0 验收、启动层、图标细节）
```

运行期依赖别删：`work/buff_catalog.csv`（启动读）、`work/06_recon/player_model_names.json`（`EmbeddedResource`，缺了编译失败）。

---

## 9. 建议的下一步顺序

1. **开游戏 → 人机局 → 开无限选BUFF → 点 3~5 张卡**，按 3.1 的三层判据看数据；把 `host.log` 与 BUFF 页计数一起留档到 `work/06_recon/`。
2. **两个新功能各验一局**（最省事的顺序）：人机局进一局看 `玩家控制` 页徽标是不是「人机局」、每行有没有「人机」标签；真人局再进一局看是不是「真人局」。技能槽位在 `功能1 → 数值修改` 里填 12 点 `改`，本局能就地加长就直接变成 12 档，加不动就下一局开局生效 —— 判据是 `BM+0xC8 - BM+0xC4` 除以 4 等于 12，以及开局能不能连点 12 次卡。
3. 若「落地涨、技能栏不变」：CE 硬件断点挂 `Hero` 技能数组写入（先定位 `0x100565C0` 内的目标字段）；`ent+0x1C0` 是 `std::map` 不是 vector（`0x100567E0` 里走 `0x1002E090` insert），别从这条链硬塞指针。
4. `build.bat` 重打包，`dist` 与 `web/` 对齐（版本已升 2.4.1）；顺手更新 `README.md` 的功能清单。
5. 首次 `git` 提交：现在 `app/*.cs`、`webapp/src/pages/`、`docs/`、`tools/` 大量文件还是未跟踪状态，先确认形态再提交。
6. 自动重连（3.3 最后一条），一行判断的事，能省掉每次重启游戏后手动点连接。

---

## 10. 已经死掉的路线（别再花时间）

- **大厅聊天解锁**：客户端词库 36096 条已能中和、包也完整发出，服务端仍清空。归档在 `docs/聊天解锁-词库中和.md`，`asset.vfs` 已还原原版。
- **新手教程跳过**：判定在服务端，键盘输入被游戏忽略，抓包被 WPA2 挡住。
- **人物无敌**：用户明确取消，不作为目标。
- **lua 里的 NOBOTS / 月卡 / 英雄觉醒 / 小岛层数 / 自动胜利**：全是服务端账号数据，PC 客户端没有对应字段（对照表见 `docs/无限选BUFF与lua脚本站位对照.md` 第二节）。

---

## 11. 2026-11-27 10:55 追加（2.4.2）：提示气泡时长 + 13 档上限溯源 + 远程扩容

- 版本：2.4.1 -> 2.4.2（`app/WildsBuff.csproj`、`webapp/package.json`）；`web/` 已重建（`assets/index-CbnGbav0.js`）。
- **提示气泡**：`webapp/src/store.js:54-86` 重写，默认 6000ms、错误 8000ms、文案每 12 字再加 1s；新增 `toastHold/toastRelease/toastDismiss`，`webapp/src/App.vue:141-155` 悬停不消失、移开续期、点一下立即关。宿主重启后生效。
- **13 档的来历**：开局建表（RVA 0x25300）按 `GetMaxSkillNum()` 循环 push 配置行，本图只有 11 行；MSVC `std::vector` 1.5 倍扩容序列 1->2->3->4->6->9->13，所以容量正好 13。**13 是 vector 容量，不是规则上限**；`V_I_Value_MaxSkillsCap` 在 gameopenconfig 里只有 4/9，也没有 13。
- **突破 13（本次新增）**：远程调用游戏自己的 `std::vector<int>::push_back`（GameLogic RVA 0x118F0，thiscall）。
  - `app/Native.cs`：新增 `CreateRemoteThread`、`WaitForSingleObject`、`GetExitCodeThread`、`VirtualFreeEx`、`MEM_RESERVE`、`MEM_RELEASE`。
  - `app/GameMemory.SkillSlots.cs`：`BuildPushStub`（BE vals / BF count / loop: B9 vec,56,E8 push_back,83 C4 04,83 C6 04,4F,75 loop / 31 C0 C3）、`RemotePushThresholds`、`SlotVectorSelfTest`、`EnsurePushWorks` 探针（先在目标进程拿临时空 vector 试 3 个值，通过才动等级表；结果按模块基址缓存）。
  - 自检：`--selftest slotstub [--want N]` 打印 stub 字节不执行；`--selftest slotpush --want N` 造空 vector 追加并回读 count/cap/值。
  - 离线核对：`work/02_scripts/pushstub_check.py`（capstone 反汇编同一套字节，确认 call/jnz 目标与栈平衡）。
- **事故（已修）**：10:45 第一次跑 slotpush，stub 尾部多写了 `pop edi/esi/ebp`（入口没压），`ret` 弹到垃圾地址，`Wilds.exe`(PID 5156) 直接退出，宿主随之退出。修法：结尾只留 `31 C0 C3`，字节已反汇编核对。
- **待验**（游戏重开后按序）：`WildsBuff.exe --selftest slotpush --want 5` -> 通过再 `--selftest slots --want 20` -> 局内「功能1 数值修改 技能槽位」填 20。

---

## 12. 2026-11-27 18:40 追加：手游拆包分析（只分析，没改代码）

完整报告：`work/12_teardown/拆包分析报告.md`。拆包样本在 `work/12_teardown/野蛮人大作战拆包/`（255 MB，`work/` 已 gitignore）。

- **结论**：手游包 `configdata` 的 266 张表 PC 端一张不缺（mobile-only=0），10 个语言表 PC 也有 → 表/文本都不是增量。真增量只有三样：`configdata/levelconfigexport/*.json`（对局规则）、版本漂移（新英雄/宠物）、VFS 格式文档 + so 符号表。
- **新数据**（`work/data/`，由 `work/02_scripts/build_gamedata.py` 生成）：items 2288 / props 2287 / heroes 1239 / buffs 2047 / ai 236 / modes 15。
- **对局类型字典**：`work/data/modes.csv` + `work/02_scripts/mode_lookup.py`。关键：`V_I_Value_ID` 是数组（chaosbrawl = [3,4,5,6]、teamduel = [7,12]）；`V_I_Bool_HasAI=1` 只有 chaosbrawl/chaosbrawl_0/chaosbrawl_1/bloodwar。`probe_matchtype.py` 已加字典交叉核对，进一局就能对齐 MatchType。
- **属性偏移（本次最实用）**：`work/02_scripts/hero_getters.py` 反汇编 `Hero::getBlood/getEnergy/getDamage/getSpeed/...`（Debug 版 getter = `mov eax,[ebp-4]; mov eax,[eax+OFF]; ret`），得到
  `血量 0x258 / 上限 0x254 / 体力 0x25C / 体力上限 0x260 / 速度 0x26C / 攻击力 0x270 / 攻击范围 0x274 / 蘑菇搜索半径 0x278 / 助攻 0x27C / 额外金币 0x2B0 / 蘑菇数量 0x3B4 / AI 0x3D0 / 等级 0x120 / 积分 0x13C`。
  其中 5 个与现有代码已知值逐个吻合（0x258/0x254/0x3D0/0x120/0x13C），脚本自带校验。
- **属性语义表**：包里的 `herodebugdata.ini` 是官方属性 ID 枚举（1=固定值 2=攻击力 3=攻击范围 … 32=杀敌回体，101~120=自定义）。
- **待做（P0-4）**：把体力/体力上限/攻击力/移动速度/攻击范围加进「功能1 → 数值修改」，写法与现有 HP 相同；局内要先读一次再写一次，确认不被每帧重算覆盖。
- **待确认**：`Entity::setAdditionalAttributes`（RVA 0x54330）可一次性写任意属性，但 `SSettingAttribute` 布局未定，属 P1。

---

## 13. 2026-11-27 21:10 追加：死亡立即复活（实测通过）+ GameLogic 符号表 + cocos2d 调用链

### 13.1 死亡立即复活（已交付，实机验证）

- **`state+4` 才是死活判据**，不是 HP。`Entity::getIsAlive`（GameLogic RVA 0xBFE0）只看 `state+4`：`0=活`，非 0=`死`；`state` 指针在 `Entity+0xF8`。HP 单独为 0 不算死。
- 实现（`app/GameMemory.cs`）：`SetPlayerMode` 新增 `mode="revive"`，`PlayerOp` 新增 `ReviveOn/ReviveError`，`PlayerTick` 新增分支：`alive==false` 时依次写 `state+4=0`、`HP=HPMax`、`state+8=0`、`ent+0x444=0`。
- 前端（`webapp/src/pages/PlayersPage.vue`）：批量区新增「立即复活」按钮（`toggleMode('revive')`，与「死亡保持」同排），行内新增 `t-revive`「速活/异常」标签。
- 自检命令：`WildsBuff.exe --selftest pmode --mode revive --on 1 --keys 233`（`--mode` 支持 revive/kill/hp/hpmax/pull，`--keys` 逗号分隔，空则取全部非本人）。
- **实测记录（2026-11-27 21:05，PID 6844，英雄 `0x22DFFF18`）**：开启前 `hp=0/274`、`state+4=1`、`state+8=-8107`、`auto[0x444]=955`；开启后 3 秒内变成 `hp=274/274`、`state+4=0`、`state+8=0`、`auto=0`；**停写 5 秒后仍保持活着**，说明游戏不会重新判死，不需要持续写。
- 与「死亡保持」的关系：两者走同一套判据的相反方向。死亡保持写 `state+8=-1` + `ent+0x444=-1` 并触发真实死亡回调（不伪造 `state+4`）；立即复活直接伪造 `state+4=0`，因为复活不需要服务器确认（人机局）。

### 13.2 GameLogic.dll 保留完整符号表（本次最大发现）

- `C:\Program Files\4399野蛮人大作战\Bin\Release.win32\GameLogic.dll`：**956 个具名导出**，全是 MSVC mangled 名，含构造函数/析构函数/vtable（`??_7xxx@@6B@`）/静态实例/全部成员方法。`libcocos2d.dll` 8192 个具名导出（另有 5617 个仅序号）。
- 已落盘：`work/06_recon/gamelogic-exports.tsv`（`RVA<TAB>name`），dump 脚本 `work/02_scripts/dump_gamelogic.py`。
- **`GameLogic.dll` 运行时基址 = `0x6AA70000`**（读 `Wilds.exe` IAT 反推，**368 票一致**）；`libcocos2d.dll` = `0x6AB80000`（398 票一致）。两者 ImageBase 均为 `0x10000000`，用 `实际地址 - RVA` 反推。
- 关键符号（RVA，可直接反汇编读成员偏移）：
  - `?Instance@BattleManager@@SAPAV1@XZ` **0x234F0**、`?create@BattleManager@@SAXABUInitData@1@@Z` 0x23500、`?enterBattle@BattleManager@@QAEXPBVSEnterBattle@room@pto@@AAV?$vector@VAIInfo...@Z` **0x275B0**、`?updateSingleFrame@BattleManager@@QAEXXZ` 0x276A0、`?deInit@BattleManager@@QAEXXZ` 0x25930
  - `?getMatchState@BattleManager@@QBE?AW4MatchState@@XZ` **0xE490** → 反汇编 `mov eax,[ecx+0x90]`，**与现有 `OFF_STATE=0x090` 完全吻合**（符号表可信的硬证据）
  - `?getCanAutoReborn@BattleManager@@QBE_NXZ` 0xE610 → `[ecx+0x88]` byte（自动复活开关，当前值 0）
  - `?getMapInfo@BattleManager@@QAEABVSMapInfo@@XZ` 0xE4D0 → 返回 `ecx+0x10C`，即 **SMapInfo 内嵌在 `BattleManager+0x10C`**
  - `?getCountDownTime@BattleManager@@QAEMH@Z` 0x27310 → 走 `[bm+0x154]`(LogicPlayMgr，本局为 **NULL**) 的 `GetParamDataById(0x4F88,0x22449,0x2FBDC5D/0x2FC036D/0x2FC2A7D)` 三次查表算差值，不是读固定字段
  - `?GetReviveCount@SMapInfo@@QBEHXZ` 0xC650、`?GetReviveTimeGap@SMapInfo@@QBEHXZ` 0xC5D0、`?GetReviveType@SMapInfo@@QBEHXZ` 0x47080
  - `?HasRevivedInPVE@LogicPlayMgr@@QBE_NXZ` 0xDF70 / `?SetHasRevivedInPVE@LogicPlayMgr@@QAEX_N@Z` 0xE190 → 都作用在 `[this+0x34]` byte
  - `?SetParamData@LogicPlayMgr@@QAEXW4PlayType@1@HHH@Z` **0xDFF0**（另有 M/N/string 三个重载 0xE070/0xE030/0xE0B0）、`?GetParamDataById@LogicPlayMgr@@QBEPBVParamData...@Z` **0xDD40**
  - `?GetMaxSkillNum@SMapInfo@@QBEHXZ` **0x47120** —— 与项目已有的 `GameLogic+0x47120` 技能槽补丁**完全一致**，反向证明符号表 100% 准确
- **推翻了「exe 无符号只能猜偏移」的旧结论**：BattleManager/SMapInfo/Hero/LogicPlayMgr 的成员偏移现在可以逐个反汇编 getter 精确拿到，不必再靠内存扫描试错。

### 13.3 cocos2d 调用链（为「进场/返厅走 call 不走模拟点击」铺路）

- `libcocos2d.dll` 运行时基址 `0x6AB80000`；**`Director` 单例 = `0x019DD9C0`**（单例槽 `cocos_base+0xAAAEEC`，来自 `?getInstance@Director@cocos2d@@SAPAV12@XZ` @ RVA 0x2B86B0）。
- **Director 成员偏移（vtable 指纹运行时验证，非反汇编猜测）**：`+0x054` Scheduler、`+0x058` ActionManager、`+0x05C` EventDispatcher、`+0x060/0x064/0x068/0x06C` 四个 EventCustom、`+0x074` GLViewImpl、`+0x078` TextureCache、`+0x0EC` Console、**`+0x0B4` = runningScene = `0x34D035A8`**（vtable `0x012EEEF0` 落在 exe .rdata，前 6 槽全指向 .text）。
- **Node 布局（运行时扫描与 dll 反汇编双向一致）**：`+0x190` = `_children`（`cocos2d::Vector<Node*>`：`{_Myfirst,_Mylast,_Myend}` 三 dword，元素 4 字节）、`+0x1A8` = `_name`（MSVC `std::string` 28 字节，SSO：buf@+0、`_Mysize`@+0x10、`_Myres`@+0x14=15）、`+0x08` = 自增 ID。runningScene 的 `_children` count=10。
- **170 个 Button 对象已定位**：只扫 `MEM_PRIVATE` 堆区找 ASCII `Btn_[A-Za-z]`，取 `str-0x1A8` 作候选基址，校验 `*基址` 是可执行 vtable —— vtable 全部等于 **`0x6B25B520` = `??_7Button@ui@cocos2d@@6BProtectedNode@2@@`**。样本：`Btn_Close@0x17B356F0`、`Btn_Yes@0x17B35B78`、`Btn_OK@0x17BCAC28`、`Btn_No@0x22B2C170`、`Btn_Follow@0x229E0A58`、`Btn_SaveRelpay@0x28928108`、`Btn_Switch@0x2892A9D0`、`Btn_Throw@0x232B8B10`。脚本 `work/02_scripts/cocos_find_btn2.py`。
- **未解决（下一步的卡点）**：`Button/Widget` 的 `_clickEventListener`（`std::function<void(Ref*)>`）在 `0x17B356F0` 的 0x600 字节内**没扫到「连续两个可执行指针」**。可能位置更靠后、或游戏用的是 `Widget::addTouchEventListener` 的 touch 回调而非 click 回调。拿到它就能 `CreateRemoteThread` 调 `Myfun(Myptr, widget)` 完成「不模拟点击的进场/返厅」。
- **反汇编坑（务必记住）**：`libcocos2d.dll` 的导出表里**部分地址不是函数入口**（`?getNotificationNode@Director` @ RVA 0x15E880 反汇编成 `vector::pop_back` 类代码；`?getActionManager` @ 0x1024EDA0 从 `dec ebp; or al,0x51` 中段开始；`?getEventDispatcher` @ 0x15E680 首句是 `push eax` 缺 prologue）。**cocos2d 侧一律用「vtable 指纹 + 内存结构扫描」运行时验证，不要信 dll 反汇编猜偏移。** GameLogic.dll 的导出则逐个核对过，可信。

### 13.4 现状与下一步

- **本局是人机局**（工具「玩家控制」页顶部显示「人机局 · 8」，9 名玩家全部标「人机」，含自己 `BE0681235` Lv1）。对局类型提示功能已生效。
- 「死亡立即复活」是**三件事里唯一不需要碰 UI/协议**的，已完成并实测。人机复活慢的现象可通过给它挂 revive 解决。
- **进场**：不能自造 `SEnterBattle`。两条候选路 —— (a) 补完 `Button::_clickEventListener` 定位后远程调用 `Btn_Match`/`Btn_Battle`；(b) 人机局由本地 `BattleManager::create` + `enterBattle` 构造，若 `SEnterBattle` 能在本地拼出来就能纯 call 进场（成本高，需先确认人机局是否也走服务器）。
- **返厅**：现有 `Settle`（写 `BattleManager+0x160(OFF_END)=0`）是主路，结算后游戏自己回大厅。兜底才是调 `BattleResult*` 的按钮回调。
- **全自动刷分**：依赖进场+返厅两条先通。当前只能做到「手动进局 → 自动改分 → 秒结算」。
### 13.6 2026-11-27 22:00 死亡触发逆向结论（未完全解决）

**目标**：搞清楚「死亡保持」为什么在某些实体上不生效，找到可靠的击杀入口。

**已确认的四处关键代码**（`GameLogic.dll`，节内偏移需 `-0x1000` 换算，下面均为 RVA）：

| RVA | 作用 | 调用约定 |
|---|---|---|
| `0x67260` | `Hero::hurt` 伤害入口 | thiscall，`ret 0xC`，栈参数 `damage, attackerId, ?` |
| `0x67440` | `Hero::setBlood` 直接写血量 | thiscall，`ret 4`，栈参数 `newHp` |
| `0x565A0` | `vtable+0x24`：`mov byte [Hero+0x15C], 1` | 标记「受过伤」 |
| `0x692E0` | `Hero::update` 段含复活判定 | — |

**`Hero::hurt` 关键分支**：
```
0x67294  cmp [ecx+0x258], 0     ; hp<=0 直接跳过整段
0x672A6  cmp eax, [ebp+8]       ; hp vs damage
0x672A9  jg  0x672DF            ; hp>damage → 正常扣血
0x672B7  mov [eax+0x258], 0     ; hp<=damage → hp 归零
0x672CA  mov [ecx+0x2B4], edx   ; Hero+0x2B4 = attackerId
0x672D8  mov eax, [edx+0x24]
0x672DB  call eax               ; → 0x565A0，置 Hero+0x15C=1
0x672DF  sub edx, [ebp+8]       ; 正常扣血分支
0x672EE  mov [eax+0x258], edx
```

**`Hero::setBlood` 钳制逻辑**：
```
0x6744F  mov [eax+0x258], ecx   ; 先无条件写入
0x67458  movzx eax, byte [edx+0x45C]
0x67461  je  0x674C1            ; 0x45C==0 → 不钳制直接返回
0x6746F  cmp eax, [edx+0x254]   ; vs hpm
0x67475  jle 0x6748B
0x6747D  ... hp = hpm           ; 上限钳制
0x6748B  cmp [ecx+0x258], 0
0x6749A  movzx eax, byte [edx+0x15C]
0x674A3  je  0x674AE            ; 0x15C==0 → [ebp-8]=1
0x674A5  mov [ebp-8], 0         ; 0x15C!=0 → [ebp-8]=0
0x674BB  mov [ecx+0x258], edx   ; hp = 0 或 1
```
**即：`0x15C == 0`（从未受伤）时血量下限被钳到 1，打不死；`0x15C != 0` 时允许归零。**

**实测（对局 `bm=230733C0`，实体 `#412 ent=34C59F18` 313/510）**：
- 远程 `CreateRemoteThread` 调 `RVA 0x67260(hero, damage=999999, attackerId=129)`，stub 21 字节，退出码 0
- 结果：`hp 313 → 0`，`Hero+0x2B4 = 129`（攻击者记录成功），`Hero+0x15C` 最低字节 `0x00 → 0x01`
- **但 `state+4` 仍为 0（活着），`state+8` 仍为 -302，此后 8 秒不变**

**对照（未受伤实体 `#548`）**：`0x2B4 = -1`，`0x15C = 0x01010100`；受伤后 `#412` 为 `0x01010101`。

**结论**：
1. `hurt` 是可靠的**伤害注入**入口（伤害统计、击杀归属、受伤回调全部走原生路径），但**不直接切换死亡状态**。
2. `Hero+0x15C` 是「是否受过伤」标志，不是死亡开关。写它就是「已经允许死」，不是「去死」。
3. `hp<=0` 的 `cmp` 全库只有 3 处（`0x67294`、`0x6748E`、`0x6BC5F`），全部在伤害/钳制函数里；**没有任何一处切换 `state+4`**。死亡状态由状态机或对战层驱动，不在 `Hero` 自身。
4. 现有「死亡保持」的 `hp=0 + [0x15C]=1` 实际就是手动复现了 `hurt` 的终态（两个字段都到位），所以它在多数实体上有效；失效场景说明还缺第三个条件（大概率在 `BattleManager` 侧的死亡扫描）。

**未解**：`state+4` 的写入者。搜索 `cmp byte [reg+0x15C], 0` 零命中（该标志用 `movzx`+`test` 读取，非 `cmp`），说明死亡判定不走这个分支。下一步应在 `BattleManager::updateSingleFrame` 或 `PlayerInfoManager` 里找「遍历实体 → 检查 hp → 置死」的循环。

**对工具的处置**：保持现有「死亡保持」实现不变（已验证可用），不引入 `hurt`（会造成伤害统计污染但杀不死，没有收益）。