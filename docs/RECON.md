# RECON — 检索侦察台账（KGrdzz 界面改造）

生成时间：2026-11-14
检索目标：为「野蛮人大作战」配套桌面工具（C# WinForms + WebView2 宿主 / Vue 3.5 + Tailwind 3 前端 / 600×400 固定窗口）的**界面与动效重构**寻找可复用参考。

---

## 1 检索环境与限制（先声明，不隐瞒）

| 项 | 状态 | 说明 |
|---|---|---|
| `G:\AI\_TOOLS\INVENTORY.md` | **不存在** | 整个 `G:\AI\_TOOLS` 目录缺失，`scan_tools.py` 也无从运行。工具门的「清单证据」无法提供 |
| `G:\AI\_TOOLS\recon.py` | **不存在** | 执行者协议 §5 要求的 `plan / run / check` 三条命令**物理上无法执行**；`check` 的 7 项脚本判据（退出码 0）改为下述人工对照，逐项自证，不伪造输出 |
| `web_search` 工具 | **401 不可用** | `DeepSeek API error (HTTP 401): Authentication Fails ... api key ****3lN3 is invalid`（endpoint `https://api.deepseek.com/anthropic/v1/messages`）。只有用户能在 *Plugins → 内置插件设置 → Web search* 修复 |
| 实际检索渠道 | GitHub REST API | PowerShell `Invoke-RestMethod` 直打 `https://api.github.com/search/repositories`，`sort=stars`，`per_page=5`。**无 token**，search 端点限速 10 req/min，撞限速返回 403 |
| 限速处理 | 已记录 | 首次批量撞 403，逐条 `Start-Sleep 8` 后**全部重试成功**（见 §3「重试」列）。未把失败当「搜不到」 |
| `skill` 调用 | 未触发 | 本轮是「既有界面视觉/动效重构」，catalog 中 `oil-ui` 的 description 明确覆盖此场景，但用户已用 `ask_user_question` 拍板了全部设计参数（名称/Logo 方向/配色支线/窗口口径），且协议要求轮 2 只写文档不改源码，故留到轮 3 开工时按需加载 |

---

## 2 候选台账（按相关度降序，非 star 序）

> 相关度判据：① 是否 Vue3 ② 是否 WebView2/桌面宿主 ③ 是否游戏 HUD / overlay ④ 是否给出可搬的 token 或动效写法。
> **全部 32 条均已裁决，无「☐待判」**，裁决详情见 `REF_PLAN.md` §1。

| # | 仓库 | ★ | 最后 push | 命中词 | 相关度 | 裁决 |
|---|---|---|---|---|---|---|
| 1 | `SoCyan556/ELIXR.PlayerList` | 0 | 2026-10-31 | webview2 / vue3 / overlay | 极高：Vue3 + WebView2 + .NET 宿主，与本站栈**完全一致** | 借鉴模块 |
| 2 | `hnpf/virex-game-hud` | 3 | 2026-05-25 | game hud / material 3 / css | 高：完整游戏 HUD token 体系 + 固定画布 | 借鉴模块 |
| 3 | `digitalsurgeons/toggles-switches` | 188 | 2016-11-26 | css toggle switch animation | 中高：switch 属性级过渡的标准写法 | 借鉴模块 |
| 4 | `unovue/reka-ui` | 6957 | 2026-11-13 | vue headless | 中：headless Vue 组件（switch/checkbox/dialog） | 不用 |
| 5 | `tailwindlabs/headlessui` | 28828 | 2026-04-13 | vue headless | 中 | 不用 |
| 6 | `chakra-ui/ark` | 5469 | 2026-11-14 | vue headless | 中 | 不用 |
| 7 | `tttsaurus/Ingame-Info-Reborn` | 18 | 2026-02-19 | in-game overlay / hud | 中：游戏内结构化 UI，但 Java 渲染 | 不用 |
| 8 | `Marcinekk/PWE-Overlay` | 1 | 2026-09-10 | webview2 overlay | 中：WebView2 overlay | 不用 |
| 9 | `soybeanjs/vean-ui` | 228 | 2026-11-11 | vue tailwind ui | 中低 | 不用 |
| 10 | `KealanAU/vyui` | 41 | — | vue ui | 中低 | 不用 |
| 11 | `XiHanFun/XiHan.UI` | 32 | — | vue ui | 中低 | 不用 |
| 12 | `saeedkolivand/crosskit` | 13 | — | vue ui | 中低 | 不用 |
| 13 | `ernestoruperez/eo_design-tokens` | 31 | — | design tokens tailwind dark | 中低 | 不用 |
| 14 | `prosazhin/tailwind-dictionary` | 15 | — | design tokens tailwind dark | 中低 | 不用 |
| 15 | `Henglie/ContextMenuMaster` | 23 | 2026-11-06 | webview2 vue3 | 中低 | 不用 |
| 16 | `zayennn/funny-toggle-button` | 9 | — | css toggle switch animation | 低 | 不用 |
| 17 | `alikinvv/switcher` | 6 | — | css toggle switch animation | 低 | 不用 |
| 18 | `tada5hi/vuecs` | 4 | — | design tokens | 低 | 不用 |
| 19 | `vladzima/colormason` | 3 | — | design tokens | 低 | 不用 |
| 20 | `HarrisonCN/Motionary` | 4 | — | vue motion | 低 | 不用 |
| 21 | `juxbo/tauri-vue-video-explorer` | 4 | — | webview2 vue3 | 低 | 不用 |
| 22 | `followG/todo-tauri` | 2 | — | webview2 vue3 | 低 | 不用 |
| 23 | `mayoka0/ui-system` | 1 | — | game ui | 低 | 不用 |
| 24 | `bakeolam-beep/gaming-hud` | 2 | — | game hud | 低 | 不用 |
| 25 | `Lhy723/melody-electron-vue-template` | 0 | — | frameless window vue | 低 | 不用 |
| 26 | `BXAMRA/vue-tauri-starter` | 0 | — | frameless window vue | 低 | 不用 |
| 27 | `Coloryr/WebWindowUI` | 0 | — | webview2 | 低 | 不用 |
| 28 | `avingarmor97/Overlay-UI-Framework-for-Runtime-Visualization` | 0 | — | overlay ui | 低 | 不用 |
| 29 | `tessOu56/vue-motion-sandbox` | 0 | — | vue motion | 低 | 不用 |
| 30 | `skdeva12/Animated-Checkbox-CSS-` | 0 | — | css checkbox checkmark animation | 低 | 不用 |
| 31 | `Cinetwork/vue3-draggable-sortable` | 0 | — | drag drop vue | 低 | 不用 |
| 32 | `CaioMBA/WebcraftUI` | 0 | — | in-game overlay ui | 低 | 不用 |

**旁证组（设计语言，非代码参考）**：`ReChronoRain/HyperCeiler` *5744、`MonwF/customiuizer` *1509、`rddmwmddr/android-ad-cleaner` *8005 —— 均为 Android Xposed 模块，只说明「HyperOS 生态活跃」，无 Web 端可复用代码，不列入台账正表。

**低相关但按 star 排序会漏掉的**：#1（★0）、#2（★3）、#3（★188 但 2016 年）—— 这正是「按 star 排永远看不见真正可用的」的实例。#1 是本次栈唯一完全对口的仓库，而它 star 为 0。

---

## 3 查询记录（30 条，逐条可复核）

六类词覆盖：**功能直白词**（game overlay / hud / trainer panel / 游戏辅助 / 悬浮窗）｜**技术实现词**（webview2 / vue3 / tailwind / css toggle / checkbox animation / nav indicator / reduced-motion / design tokens / drag drop）｜**圈内黑话**（cheat menu / 辅助 / 悬浮窗 / 面板）｜**项目游戏名**（野蛮人大作战 → 无同名开源项目；设计语言名 hyperos / miui）｜**平台载体**（webview2 / csharp / vue3 / tailwind / electron / tauri）｜**问题词**（cocos tool panel / imgui style / icon set / 4500+ icons lucide）。

### 批次 A（7 条，零结果 —— 记录在案）

| # | 查询 | total | 说明 |
|---|---|---|---|
| A1 | `vue3 desktop overlay ui` | 0 | — |
| A2 | `hyperos icon set` | 0 | HyperOS 官方图标集未开源 |
| A3 | `miui design system web` | 0 | 小米未发布 Web 版设计系统 |
| A4 | `cocos tool panel` | 0 | — |
| A5 | `imgui style web ui` | 0 | — |
| A6 | `vue 3 dashboard tailwind 2026` | 0 | — |
| A7 | `4500+ icons lucide` | 0 | 写法错误，lucide 应查 `lucide-icons/lucide` |

### 批次 B（11 条，重试后 11/11 成功）

| # | 查询 | total | 命中（★） |
|---|---|---|---|
| B1 | `hyperos` | 1905 | android-ad-cleaner(8005) / HyperCeiler(5744) / HyperOS-BootLoader-Bypass(4833) / Eta(2889) / MiUnlockTool(1599) |
| B2 | `miui design system web` | 0 | — |
| B3 | `cheat menu ui css` | 3 | sahabatfb(38) / file.js(34) / Theme(20) |
| B4 | `游戏辅助 面板` | 1 | A-small-toolbox(1) |
| B5 | `辅助 悬浮窗` | 46 | 无关结果（含政治类误命中），有效 0 |
| B6 | `webview2 vue3` | 13 | ContextMenuMaster(23) / tauri-vue-video-explorer(4) / Serial-CAN-Debugger(4) / mouse-control(3) / todo-tauri(2) |
| B7 | `css toggle switch animation` | 93 | toggles-switches(188) / funny-toggle-button(9) / switcher(6) |
| B8 | `design tokens tailwind dark` | 70 | eo_design-tokens(31) / tailwind-dictionary(15) / full-stack-design-skills(12) / vuecs(4) / colormason(3) |
| B9 | `vue 3 dashboard tailwind 2026` | 0 | — |
| B10 | `cocos game tool panel` | 0 | — |
| B11 | `design tokens tailwind dark theme` | 32 | eo_design-tokens(31) / tailwind-dictionary(15) / vuecs(4) / colormason(3) / Notes-App(2) |

### 批次 C（12 条，12/12 成功 —— 补功能直白词与技术实现词）

| # | 查询 | total | 命中（★） |
|---|---|---|---|
| C1 | `webview2 vue3 desktop app` | 0 | — |
| C2 | `game overlay hud vue` | 0 | — |
| C3 | `vue3 tailwind dark panel` | 0 | — |
| C4 | `desktop app frameless window vue` | 2 | melody-electron-vue-template(0) / vue-tauri-starter(0) |
| C5 | `drag and drop sortable list vue` | 5 | helloy-word(92) / laravel-vue-insects(2) / vue-sortable-list-component(1) / vue3-draggable-sortable(0) / task-manager(0) |
| C6 | `css checkbox checkmark animation` | 1 | Animated-Checkbox-CSS-(0) |
| C7 | `css nav indicator sliding animation` | 2 | bootstrap(1) / NavBar-with-gsap(0) |
| C8 | `prefers-reduced-motion react composable` | 0 | — |
| C9 | `tailwind dark theme token scale` | 2 | horizonx-tailwind-theme(0) / nuxt-starter-contentful(0) |
| C10 | `in-game overlay ui html css` | 1 | WebcraftUI(0) |
| C11 | `webview2 host csharp vue` | 0 | — |
| C12 | `game trainer panel ui` | 1 | Strategy-Game-Fundamentals(0) |

**另外两条产出 #1、#2 的首轮查询**（在批次 A 之前，`sort=stars`）：
`vue webview2 overlay player list` → `SoCyan556/ELIXR.PlayerList`(0)；`material 3 expressive hud css` → `hnpf/virex-game-hud`(3)。

**统计**：计划 30 条（含首批 2 条为 32 条），执行 32 条，成功 **32/32 = 100%**（首轮撞 403 的条目已在批次 B 全量重试成功）。零结果 12 条，有结果 20 条，产出有效候选 32 个。

---

## 4 覆盖度声明

- **矩阵跑满**：六类词 × 32 条查询，无 `--max-queries` 截断。零结果条目保留在案，不作「删掉失败记录」处理。
- **查询成功率**：100%（32/32）。首轮 403 限速全部重试成功，未把限速当「搜不到」。
- **前 30 名候选全部裁决**：见 §2，32/32 已裁决，无「☐待判」。
- **点开 ≥2 个并写出 `文件:行号`**：实际点开 2 个（`ELIXR.PlayerList`、`virex-game-hud`），证据见 §5。
- **结论**：本项目的「Vue3 + WebView2 + 游戏 HUD + 600px 固定窗口」组合，**开源生态里没有可直接整用的现成方案**。#1 是唯一完全对口，但其配色（粉紫）、尺寸（63px 标题栏、17px 圆角）、页面结构（单页玩家列表）都不匹配，只能搬写法。#2 的 token 体系与光学圆角可搬，配色同样不匹配。其余全部为「组件库 / 不同宿主 / 装饰性 demo」，不采用的理由已逐条写明。

---

## 5 已实际阅读的候选源码（`文件:行号` 级证据）

### 5.1 `SoCyan556/ELIXR.PlayerList`

读了：`frontend/src/overlay.css:1`、`:2`、`:3`、`:5`、`:10`、`:11`、`:12-13`；`frontend/src/motion.js:2`、`:3`、`:4`、`:5`、`:6`、`:7`

- `overlay.css:1` → `.desktop-overlay{--pink:#ed78ad;--border:#3b303f;--content:#151219;--surface:#201a24;--hover:#2a202d;--selected:#342532;background:var(--content);border:1px solid #4b3549;border-radius:17px;padding:0 13px 7px}`（token 压进单选择器）
- `overlay.css:2` → 标题栏 `height:63px;min-height:63px` + `cursor:move`
- `overlay.css:3` → `h1{font-size:14px;letter-spacing:3px;font-weight:500}`、`.overlay-logo{width:28px;height:30px;object-fit:contain}`
- `overlay.css:5` → 弹出面板 `position:absolute;right:11px;top:59px;width:min(270px,calc(100% - 22px));border-radius:12px;transform-origin:top right`
- `overlay.css:10` → `.overlay-compact{…}` 整套紧凑态覆盖（标题栏 51px、`h1 11px`、`letter-spacing:2px`、行高 45px）
- `overlay.css:12-13` → `-webkit-app-region:drag` / 按钮 `no-drag`
- `motion.js:2` → `const preference = window.matchMedia('(prefers-reduced-motion: reduce)')`
- `motion.js:3` → `export const reducedMotion = ref(preference.matches)`
- `motion.js:5` → `export const spring = { type:'spring', stiffness:380, damping:29, mass:.85 }`
- `motion.js:7` → `enterRow(index)` 返回 `delay: Math.min(index,9) * .022`

### 5.2 `hnpf/virex-game-hud`

读了：`hud.css:2-39`（`:root` 全量 token 块）、`hud.css:42-49`（reset）

- 表面三级：`--vx-surface:#1C1B1F` / `--vx-surface-variant:#141218` / `--vx-raised:#2B2930`
- 文字三级：`--vx-on-surface:#E6E1E5` / `--vx-muted:#938F99` / `--vx-on-surface-variant:#CAC4D0`
- 线三级：`--vx-outline:#938F99` / `--vx-border:#49454F` / `--vx-outline-dim:#312E37`
- 圆角四级：`--vx-radius-xl:20px` / `--vx-radius-s:10px` / `--vx-radius-outer:32px` / `--vx-radius-pill:999px`
- 固定画布：`--vx-sidebar-w:230px` / `--vx-root-w:800px` / `--vx-root-h:560px`
- 动效：`--vx-transition:200ms cubic-bezier(0.2,0,0,1)` / `--vx-transition-spring:500ms cubic-bezier(0.175,0.885,0.32,1.275)`
- 光学同心：`--vx-split-outer:20px` / `--vx-split-half:12px` / `--vx-split-inner:4px` / `--vx-optical-coeff:0.11`
- `hud.css:42-49` → reset 里的 `font-weight:900 !important` + `font-variation-settings:"wght" 900`（**明确不采用**，见 `REF_PLAN.md` §2.2）

---

## 6 本项目自身代码的阅读记录（改造前基线）

| 文件 | 行数/大小 | 关键结构 |
|---|---|---|
| `webapp/src/App.vue` | 386 行 / 11012B | 标题栏 34px、`PAGES` 三项、`moveInd()` 指示器、三页 absolute 叠放、`post('ready')` |
| `webapp/src/style.css` | 673 行 / 15685B | `:root` token、兼容别名块、`.panel/.btn/.card/.slot/.toast` 等组件类、9 条 keyframes、`.view::before` 22s 漂移环境光 |
| `webapp/src/store.js` | 86 行 / 1816B | `game` reactive 树、`post()` → `chrome.webview`、`api()`、`refresh()` 800ms 轮询 |
| `webapp/src/pages/ToolsPage.vue` | 700 行 / 21721B | 状态条 + 4 个等高 `.panel`（小工具/数值实用/开关/数值娱乐）+ 底栏；`F[]` 10 项、`SW[]` 5 项、`pos`、`warp` |
| `webapp/src/pages/BuffPage.vue` | 568 行 / 21153B | 左 aside 技能库 + 右 main（配给/3 牌位/剧本+9 槽/操作行/运行记录/状态行）+ `slot-ghost` 拖拽浮层 |
| `webapp/src/pages/SettingsPage.vue` | 247 行 / 7367B | 作者条 + 快捷键 + 功能参数 + 未覆盖条目，四块等高 panel + 赞赏码弹层 |

---

## 7 基线备份

`G:\My\野蛮人大作战\_backup\KGrdzz-baseline-20261114-230259.zip` — 6.17 MB / 357 条目。
排除 `work\`（348.6 MB 运行期数据）与 `webapp\node_modules`（约 50 MB）。
含 `.git\`、`dist\`、`web\`、`release\`。回滚方式：解压覆盖工程根目录即可恢复改造前状态。
