# 无限选BUFF（2.4.0）与 lua 脚本功能对照

本文记录两件事：

1. 2.4.0 新增的「无限选BUFF」开关到底改了内存里的什么，为什么不能像安卓脚本那样"冻结计数"。
2. `spoiler_script_barbarq_vip.lua`（2848 行，GameGuardian 脚本）里那些功能，在本 PC 端哪些有等价实现、哪些根本没有对应的内存可改。

---

## 一、无限选BUFF

### 1.1 原脚本怎么做的

lua 的 `SKILLS()`（第 1919–1944 行）：

```
gg.searchNumber("0~4;1;16843008;65;49::41", 4)
gg.refineNumber("0~4", gg.TYPE_DWORD)
p = gg.getResults(1)
p[1].value = "0"; p[1].freeze = true
```

找的是一个 **0~4 的已占技能槽计数**，冻结在 0 → 游戏永远认为还有空槽，于是能一直选技能。这是手游包里的本地结构（战后上报，按钮亮不亮本地说了算）。

### 1.2 本作不一样：出卡次数由「等级分数表长度」硬限制

- `BattleManager + 0xC4` = `vector<int>` 等级分数表，`(0xC8 - 0xC4) / 4` = 一局最多升到第几档；**自带道具 10 档，不带 9 档**。
- `FUN_10055780`（能不能升级）：

  ```c
  maxLv = (BM->0xC8 - BM->0xC4) / 4;
  if (scoreLevel + 1 >= maxLv) return false;
  if (score < thr[scoreLevel + 1]) return false;
  ++scoreLevel;
  ```

- `FUN_1004CCC0`（重掷/补三张卡）开头硬校验：`if (pool->0x0C != entity->0x140 - 1) return;`

把表长直接改成 60 实测**必崩**：`GameLogic.dll + 0x66D80`，访问违例 0xC0000005 —— `FUN_10066C30` 里 `imul ecx, eax, 0x2710` 按等级索引取配置记录，越界后解引用空指针。全 DLL 里 `imul reg, 0x2710` 共 9 处（0x10025B84 / 0x10025CA4 / 0x10025EB1 / 0x10025FD1 / 0x10026358 / 0x100264E4 / 0x10066C68 / 0x10066C95 / 0x10068144），一个个 patch 也绕不开"没有第 11 档的配置"这件事。

**结论：等级上限是配置硬上限，不能突破，只能让等级一直在最高档附近循环。**

### 1.3 实现方式：钉在最高档前一级 + 两段式重写分数

`app/GameMemory.cs` 的 `EndlessPickStep()`，每 50ms（`LockLoop`）跑一次：

1. `maxLv = (0xC8 - 0xC4) / 4`，`top = maxLv - 1`，`freeze = top - 1`。
2. 读 `Entity + 0x140`（分数等级索引）。**没到 top 就不管**，让游戏自己正常升级出卡。
3. 到了 top（这一档的卡已经点完，再升就出不了了）：
   - 第一段：`Entity+0x140 = freeze`、`Entity+0x3E0 = freeze`、`Entity+0x13C = thr[freeze+1] - 1`；
   - 隔 120ms 第二段：`Entity+0x13C = thr[freeze+1]`。
4. 分数跨过阈值 → `FUN_10055780` 判定可升级 → `scoreLevel` 回到 `freeze+1` = `top` → 游戏重新发三张卡，同时 `pool+0x0C` 与 `entity+0x140 - 1` 对得上，`FUN_1004CCC0` 的重掷校验也过。

因为写入的等级永远 ≤ `top < maxLv`，不会触发任何按等级取配置的越界，实测不崩。

### 1.3.1 局内实测记录（2026-11-26）

自检入口：`WildsBuff.exe --selftest endless [--force 1|2] [--on 1 --seconds N]`，日志写 `work/04_logs/selftest.log`。

- `--force 1`（跨档验证，低风险）：lv=1、分数压到 119，再写 120 →
  `t=0.3s lv=2 分数=120 上次出卡=1 卡池级=2 手牌=3 卡=cfg:120370020/cfg:462280020/cfg:120340020`。
  说明**写 `0x13C` 确实能触发游戏自己的升级判定并重发三张卡**，机制成立。
- `--force 2`（顶档循环，模拟已到 lv=9）：把 lv 写 9、`0x3E0` 写 8、分数写 2319，再开开关 →
  每约 2 秒出现一次「lv 8 → 9、卡池级 +1、手牌换成全新三张」，8 秒内连出 6 手，全程不崩。
  本局 `thr[0..9] = 0, 20, 120, 220, 320, 520, 820, 1220, 1720, 2320`（`bm=262B2CE8`，`maxLv=10`）。
- **踩过的坑（重要）**：曾试图在循环里把卡池 `vector` 的 end 指针（`Entity+0x3F4`）改小来"修剪"膨胀的计划条目，
  结果卡池被写坏（手牌出现 `cfg:0`），约 5 秒后客户端崩溃：
  `Wilds.exe 1.0.93.37 / GameLogic.dll / 0xC0000005 / 偏移 0x0000C0EA`。
  → **结论：不要碰 `0x3F0` 这个 vector 的任何指针字段**，只能写 `0x140 / 0x13C / 0x3E0` 这三个 int。

### 1.3.2 节奏与上限

- 每送出一手后 `_epNext = now + 2000`：最快 2 秒一手，避免 50ms 疯狂重发。
- 卡池计划条目每次出牌 `+3`（`卡池级 = count / 3`），会一直累加，所以按局计数：
  每局最多送 **40 手**，到顶自动关闭并记日志「本局已送出 40 手，自动关闭」，重启开关可继续。
- 因此实测时不要长时间挂着开关跑：40 手约合 80 秒满速循环。

### 1.4 用法与配套

- 「工具」页打开 **无限选BUFF** 开关（需在局内，未开局会提示"未定位到对局"）。
- 自动装填（BUFF 页）原来跑到 9/9 就停，开了这个开关后改成**循环**：跑完一轮回到第 1 手继续，因为手数已经不再受 9 档限制。
- 关掉开关即恢复原样，等级回落到游戏自己算的档位（不会留下脏值：只回退 1 档）。

### 1.5 边界

- 人机 / PVE（本地模拟）完全可控；真人局技能与分数会被主机/服务端比对，历史上"改技能 ID / 体力无限 / 攻击距离"都被踢过，本功能改的是当局分数与档位，属于同一类上报面，请自行只在人机局使用。
- 不要同时开「自动装填」手动点卡，两边都在写 `CSkillRandom` 的最后 3 条，会互相盖。

---

## 二、lua 脚本功能对照表

| lua 函数 | 做什么 | 本 PC 端 |
| --- | --- | --- |
| `SKILLS()` | 冻结已占技能槽计数 → 一直能选 | **已实现**：无限选BUFF（机制不同，见上） |
| `FREEZE()` | 把 `.so` 里的 `100.0` 改成 `99999`（技能冷却/间隔常量） | **已覆盖**：道具无间隔（本作是 C# 侧写状态 buff 帧数 = -1） |
| `NOBOTS()` | 匹配参数 `256 → 257`（去掉机器人） | 无对应：匹配在服务端，客户端无该字段 |
| `CHAT()` | 同上，`257` 解锁命令聊天 | 无对应：词库/权限在服务端（本项目另有「聊天解锁-词库中和」走协议，不是内存） |
| `AUTOW()` | 冻结两个结算值 → 自动胜利 | 无对应：结算在服务端 |
| `Mission()` | 宠物关卡等级 | 无对应：账号数据在服务端 |
| `MonthlyCard()` / `PetAdv()` / `McQuest()` | 月卡、宠物进阶、月卡任务 | 无对应：账号数据在服务端（lua 用负 int32 当无符号远期，只对手游本地缓存有效） |
| `HR1–HR14` | 英雄觉醒等级 | 无对应：账号数据在服务端 |
| 小岛层数 / 奖励量 | 改关卡层数与奖励 | 无对应：关卡与奖励由服务端下发 |
| `GodMode` | 无敌 | **不做**：用户明确取消（且真人局必被比对） |
| 外壳自更新 | 从远程拉新脚本执行 | 不移植：与本项目无关，且是 RCE 面 |

### 还能做但本轮没做的（留给后续）

- **改已拥有技能槽位**：改 `0x26CDE0xx` 一带只改到方案缓存，界面无变化；需要硬件断点抓"添加技能"那个写入函数，找到后可以直接把某一格换成任意技能（比"选卡"更彻底）。
- **图标图集解析**：卡池里的 `SkillConfig*` 只给了 id，界面图标需要解析图集才知道长什么样；解析后 BUFF 页可以按真实图标排卡，而不是现在的文字列表。

---

## 三、真实选卡（2.4.0 新增，2026-11-26）

「无限选BUFF」只负责把牌一直发出来；牌点下去有没有落到人身上，是另一条链路。本节记的是那条链路和它的补丁。

### 3.1 点卡链路（反汇编核对，GameLogic.dll 1.0.93.37）

```
1007B0C8  mov  edx,[ebp-0x344]      ; cardNo（1..3）
1007B0CE  push edx
1007B0CF  mov  ecx,[ebp-0x3D0]      ; Hero::getSkillRandom() → CSkillRandom*
1007B0D5  call 0x1004C980           ; SelectSkill(cardNo)
1007B0DA  cmp  eax,-1 ; je 跳过
1007B0EE  push 0 ; push 0 ; push cfg ; ecx=entity ; call 0x100565C0   ; 真的建技能
```

`SelectSkill(0x1004C980)` 内部（逐条对着 hex 核过）：

```
ecx = this (CSkillRandom*)
[this+0x0C] = selected.size()                    ; 卡池级
idx = 3*[this+0x0C] + cardNo - 1                 ; cardNo 来自 [ebp+8]
if (idx >= canSel.size()) { eax = -1; return }   ; 越界时不 push_back
selected.push_back(idx)
plan = canSel[idx]; eax = getConfigID(plan)      ; call dword [logic+0xC82E8]
```

发牌 `ReFire(0x1004CCC0)`：

```
if ([this+0x0C] != scoreLv - 1) return           ; scoreLv = [entity+0x140]，取值函数 0x1000BF20
往 canSel 追加 3 条；界面取 canSel[canCount-3 .. canCount-1]（最后三条）
```

⇒ 界面永远显示**最后三条**；原版按 `3*卡池级` 取，两者只有在「发一手点一手」时才重合。一旦「无限选BUFF」让发牌跑在点卡前面，`3*卡池级 + cardNo - 1` 就落到旧窗口，或者直接越界返回 -1 —— 表现就是「点了没反应」或「给的技能不是那张卡」。

### 3.2 补丁

钩子挂在 `SelectSkill` 的函数入口 `0x1004C980`，不是某一条调用点 —— 入口前 5 字节正好是
`55 8B EC 6A FF`（push ebp / mov ebp,esp / push -1），是干净的指令边界，换成 `E8` 跳跳板。
这样不管卡从哪条分支点下去（人类点击 / 自动选择 / 重连补偿）都会走到同一个跳板；跳板自己做：

```
if (control[0] != 1) { 55 8B EC 6A FF; jmp 0x1004C985 }   ; 未启用 = 补跑入口 5 字节再回函数体
inc [control+24]                               ; 调用计数（诊断用）
canCount = (canEnd - canBegin) / 16
idx = canCount - 3 + cardNo - 1                ; 卡号异常时钳到 [canCount-3, canCount-1]
plan = canSel[idx]; eax = getConfigID(plan)
inc control[4]（落地数）; ret 4
```

- **不往 selected 里 push** ⇒ 卡池级不再增长 ⇒ 发牌校验一直对得上，每一手都真实落地，没有「几手就再也加不上」的上限。
- 没启用时按原字节写回，不留痕迹；崩溃/断线留下了自家跳板，再用时按页内魔数（`stub+0xF80`：magic + site + control）认领，不会覆盖别人的补丁。
- 只用 eax/ecx/edx；ebx/esi/edi 一个都不碰（调用方按保留寄存器对待）。

诊断位（`control+24..36`）：调用计数、最近一次 canCount / cardNo / idx，前端 BUFF 页状态条直接读，
用来判断「牌在但点了不加」是卡在入口没被调用，还是解出了 cfg 但游戏内部拒绝了。

### 3.3 自检

```
WildsBuff.exe --selftest stub                  ; 只打印跳板字节，不碰游戏
WildsBuff.exe --selftest switch --key skill_pick --on 1
WildsBuff.exe --selftest switch --key skill_pick --on 0
```

`--selftest stub` 输出的 124 字节用 capstone 反汇编核对过：两处 `jmp` 目标分别是 `logic+0x4C980`（原函数）和跳板内 armed 段，`call dword [logic+0xC82E8]` 指向 getConfigID，`ret 4` 弹掉 cardNo，全部边界都钳过。

2026-11-26 活体验证（PID 1008，GameLogic=6AB10000）：装 → 接管 → 关 → 原字节 `E8 A6 18 FD FF` 完全还原，游戏全程 Responding。**「点卡真的加技能」「槽位数能不能超」还需要在人机局里点牌确认。**

### 3.4 换卡

「换卡」把选中的三条 plan 复制到 `canSel` 的**最后一手窗口**（`canCount-3`）；如果 `3*卡池级` 指向别的窗口，两个窗口一起写，原版取法和补丁取法都能拿到同一技能 —— 界面显示什么，点下去就是什么。
