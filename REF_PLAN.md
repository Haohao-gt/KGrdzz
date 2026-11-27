# REF_PLAN — 复用决策台账（KGrdzz 界面改造）

> 本文档对 `RECON.md` §2 台账里的每一个候选给出**裁决**（三档：直接用 / 借鉴模块 / 不用），
> 每条都写清「借鉴哪个文件的哪个算法」「改了什么」「为什么不能整用」。
> 裁决依据是**实际读过的源码**，不是 README 摘要。读过哪些行见 `RECON.md` §5。

---

## 0 总体原则

1. **栈固定，不换宿主**：C# WinForms + WebView2 是既有宿主（`app/Program.cs`、`app/lib` 内置 WebView2 托管库）。
   Electron / Tauri 类模板一律不用，换宿主属于「改底层逻辑」，用户明确禁止。
2. **不加运行时依赖**：`webapp/package.json` 现在 `dependencies` 只有 `vue ^3.5.13`。
   组件库 / 动画库一律不用，动效全部用 CSS transition/animation + transform/opacity，少量用 Web Animations API。
3. **只借鉴写法与结构，不复制文件**：两个真正对口的候选仓库根目录都未见 LICENSE 文件
   （检索台账未记录 license 字段），因此按「读写法、自己重写」处理，规避授权问题。
4. **颜色与命名以用户拍板为准**：石墨深空 + 单一低饱和科技蓝。任何候选自带的粉紫/香芋紫强调色都不采用。

---

## 1 裁决表

| # | 候选 | star | 裁决 | 一句话理由 |
|---|---|---|---|---|
| 1 | `SoCyan556/ELIXR.PlayerList` | 0 | **借鉴模块** | 唯一的 Vue3 + WebView2 + .NET 组合，overlay.css / motion.js 的写法可直接照抄结构 |
| 2 | `hnpf/virex-game-hud` | 3 | **借鉴模块** | 唯一给出完整「游戏 HUD 设计 token 体系 + 固定画布」的纯 CSS 实现 |
| 3 | `digitalsurgeons/toggles-switches` | 188 | **借鉴模块** | switch 拆成三个可过渡属性的思路正确，现有实现已在用，补齐 reduced-motion 分支 |
| 4 | `unovue/reka-ui` | 6957 | 不用 | headless 组件库，需新增依赖；3 个轻量控件自写即可 |
| 5 | `tailwindlabs/headlessui` | 28828 | 不用 | 同上，且 peer 依赖会锁死 tailwind 版本区间 |
| 6 | `chakra-ui/ark` | 5469 | 不用 | Zag.js 状态机套壳，为 3 个控件引入整套状态机不划算 |
| 7 | `soybeanjs/vean-ui` | 228 | 不用 | 完整组件库；换框架＝重写三页全部模板，且会引入它自己的审美 |
| 8 | `XiHanFun/XiHan.UI` | 32 | 不用 | 同 #7 |
| 9 | `saeedkolivand/crosskit` | 13 | 不用 | 同 #7 |
| 10 | `KealanAU/vyui` | 41 | 不用 | 同 #7 |
| 11 | `tttsaurus/Ingame-Info-Reborn` | 18 | 不用 | Java / Minecraft Forge mod，游戏内 GUI 渲染，无 DOM/CSS，技术上不可复用 |
| 12 | `Marcinekk/PWE-Overlay` | 1 | 不用 | WebView2 overlay 但可借鉴的只是宿主透明层设置，与现有 WinForms 宿主重复，前端零代码 |
| 13 | `Lhy723/melody-electron-vue-template` | 0 | 不用 | Electron 宿主，栈不符 |
| 14 | `BXAMRA/vue-tauri-starter` | 0 | 不用 | Tauri 宿主，栈不符 |
| 15 | `juxbo/tauri-vue-video-explorer` | 4 | 不用 | Tauri 宿主，栈不符 |
| 16 | `followG/todo-tauri` | 2 | 不用 | Tauri 宿主，栈不符 |
| 17 | `Coloryr/WebWindowUI` | 0 | 不用 | 通用 WebView 窗口壳，与既有宿主重复 |
| 18 | `ernestoruperez/eo_design-tokens` | 31 | 不用 | 「从别的格式生成 token」的构建工具；我们手工定 20 个色板，不需要生成管线 |
| 19 | `prosazhin/tailwind-dictionary` | 15 | 不用 | 同 #18（token 字典校验） |
| 20 | `tada5hi/vuecs` | 4 | 不用 | 同 #18 |
| 21 | `vladzima/colormason` | 3 | 不用 | 从图片抽调色板，与「拍板定色」冲突 |
| 22 | `mayoka0/ui-system` | 1 | 不用 | 单文件 demo 级，无可借鉴结构 |
| 23 | `bakeolam-beep/gaming-hud` | 2 | 不用 | 同 #22 |
| 24 | `avingarmor97/Overlay-UI-Framework-for-Runtime-Visualization` | 0 | 不用 | C++17 + IMGUI，渲染方式完全不同 |
| 25 | `HarrisonCN/Motionary` | 4 | 不用 | 滚动驱动动画（IntersectionObserver）；本窗口只有内部列表滚动，无整页滚动场景 |
| 26 | `Henglie/ContextMenuMaster` | 23 | 不用 | WebView2 自定义右键菜单工具；现有槽位右键（清空）已实现，不需要 |
| 27 | `ReChronoRain/HyperCeiler` | 5744 | 不用 | Android Xposed 系统模块，与 Web 前端零交集；仅作「HyperOS 设计语言」旁证 |
| 28 | `MonwF/customiuizer` | 1509 | 不用 | 同 #27 |
| 29 | `rddmwmddr/android-ad-cleaner` | 8005 | 不用 | 同 #27 |
| 30 | `alikinvv/switcher` | 6 | 不用 | 依赖 jQuery + anime.js（引依赖），且是装饰性弹跳开关 |
| 31 | `zayennn/funny-toggle-button` | 9 | 不用 | 纯装饰弹跳，违反「禁止夸张弹跳缩放位移动画」 |
| 32 | `tessOu56/vue-motion-sandbox` | 0 | 不用 | 动画试验场，无工程结构 |

> 台账共 32 条，**全部已裁决，无「☐待判」**。前 30 名覆盖完毕，32 之后无新增候选。

---

## 2 借鉴模块 · 逐条落地说明

### 2.1 `SoCyan556/ELIXR.PlayerList` → 借鉴 6 处写法

**读过：`frontend/src/overlay.css:1`、`:2`、`:3`、`:5`、`:10`、`:11`、`:12-13`；`frontend/src/motion.js:2-7`**

| 借鉴点 | 源码位置 | 原写法 | 我怎么改 | 为什么不能整用 |
|---|---|---|---|---|
| token 压进单选择器 | `overlay.css:1` | `.desktop-overlay{--pink:#ed78ad;--border:#3b303f;--content:#151219;--surface:#201a24;--hover:#2a202d;--selected:#342532;background:var(--content);border:1px solid #4b3549;border-radius:17px;padding:0 13px 7px}` | 保留 `:root` 定义（因为三页 + 弹窗都要用），但把它那条「背景/边框/圆角/内距四件套绑在容器上」的写法用于标题栏与弹窗容器 | 它的配色是粉紫系（`--pink:#ed78ad`），与拍板的石墨灰+科技蓝冲突；圆角 17px 在 600×368 里过大 |
| 标题栏固定高 + 拖拽语意 | `overlay.css:2` | `height:63px;min-height:63px` + `cursor:move` | `.tb{height:32px;flex:none;cursor:default}`，只有 logo/标题区 `cursor:move` 拖拽 | 63px 太高，我们只有 400px 总高 |
| 小字号 + 宽字距的品牌标题 | `overlay.css:3` | `h1{font-size:14px;letter-spacing:3px;font-weight:500}` | `.brand-name{font-size:14px;letter-spacing:2.4px;font-weight:600}`（`KGrdzz` 用宽字距，省竖向空间又不靠大字撑气场） | 字距 3px 在 6 个字母上会散架，降到 2.4 |
| 弹层从锚点展开 | `overlay.css:5` | `position:absolute;right:11px;top:59px;width:min(270px,calc(100% - 22px));border-radius:12px;transform-origin:top right` | 赞赏码大图弹层用 `width:min(320px,calc(100% - 32px))` + `transform-origin:center`；`min()` 写法直接照抄 | 它是右上角设置面板，我们是居中模态，锚点不同 |
| 紧凑态整套覆盖 | `overlay.css:10` | `.overlay-compact{...}` 把标题栏 51px、`h1 11px`、`letter-spacing:2px`、行高 45px 全改一遍 | 我们的窗口尺寸固定，不需要运行时紧凑态；但**继承它的「密度三档」思路**——把「字号/行高/内距」打包成 `.dense` 修饰类，供 200% 缩放时降级 | 我们没有可变的窗口尺寸，做整套 compact 覆盖是死代码 |
| `app-region` 拖拽区 | `overlay.css:12-13` | `-webkit-app-region:drag` / 按钮 `no-drag` | **不采用**：我们的宿主是 WinForms，拖拽由 `post('drag')` 消息交给 C# 处理（`App.vue` 的 `startDrag` 已实现），WebView2 不认 `app-region` | 平台机制不同，照抄会失效 |
| reduced-motion 响应式 ref | `motion.js:2-4` | `const preference = window.matchMedia('(prefers-reduced-motion: reduce)')` / `export const reducedMotion = ref(preference.matches)` / 监听 `change` 同步 | 新建 `webapp/src/motion.js`，同样三行；CSS 侧已有 `@media (prefers-reduced-motion: reduce)` 全局降级，JS 侧只有「拖拽 ghost 跟手」这类需要读值的场景用 | 它是 framer-motion 生态，我们不引库，`spring` 对象用不到 |
| 列表错峰入场 | `motion.js:7` | `enterRow(index)` 返回 `delay: Math.min(index,9) * .022` | CSS 变量方案：列表项 `style="--i:{{Math.min(idx,9)}}"`，`animation-delay:calc(var(--i) * 22ms)`。**9 行封顶正好对应我们 9 个牌槽** | 它返回 framer-motion 的 props 对象，我们只需要 delay 数值 |

### 2.2 `hnpf/virex-game-hud` → 借鉴 token 体系与光学圆角

**读过：`hud.css:2-39`（`:root` 全量 token 块）、`:42-49`（reset）**

| 借鉴点 | 源码位置 | 原写法 | 我怎么改 |
|---|---|---|---|
| 三级表面 + 三级文字 + 三级线的命名 | `hud.css:2-39` | `--vx-surface:#1C1B1F` / `--vx-surface-variant:#141218` / `--vx-raised:#2B2930`；`--vx-on-surface:#E6E1E5` / `--vx-muted:#938F99` / `--vx-on-surface-variant:#CAC4D0`；`--vx-outline:#938F99` / `--vx-border:#49454F` / `--vx-outline-dim:#312E37` | 现有 `p1/p2/p3 + t1/t2/t3` 语义不清（p1 是面板还是表面？）。**保留旧变量名做别名**（见 `style.css` 兼容块），新增语义层 `--surf-1/--surf-2/--surf-3`、`--txt-1/--txt-2/--txt-3`、`--edge/--edge-soft`，避免三页大改时歧义 |
| 两级动效曲线 | `hud.css:2-39` | `--vx-transition:200ms cubic-bezier(0.2,0,0,1)`；`--vx-transition-spring:500ms cubic-bezier(0.175,0.885,0.32,1.275)` | `--e-out:cubic-bezier(0.2,0,0,1)`（比现在的 `(0.22,0.61,0.36,1)` 更干脆，符合 HyperOS 的手感）；spring 曲线**降幅使用**：`--e-spring:cubic-bezier(0.34,1.12,0.64,1)`（原来 1.28 过冲太大，用户禁止夸张回弹） |
| 四级圆角 + 光学同心系数 | `hud.css:2-39` | `--vx-radius-xl:20px` / `--vx-radius-s:10px` / `--vx-radius-outer:32px` / `--vx-radius-pill:999px`；`--vx-split-outer:20px / --vx-split-half:12px / --vx-split-inner:4px / --vx-optical-coeff:0.11` | 改为 `--r-sm:4px --r:6px --r-lg:9px --r-pill:999px`，并落地光学同心公式：内层圆角 = `max(2px, 外层圆角 - 内边距 × 0.11)`，用在「面板里嵌槽位」这一层（牌位 → 图标圆角、面板 → 内嵌输入框） |
| 固定画布尺寸变量 | `hud.css:2-39` | `--vx-sidebar-w:230px` / `--vx-root-w:800px` / `--vx-root-h:560px` | 我们的画布由宿主锁定，但仍把关键尺寸提成变量便于校验：`--w-win:600px --h-win:400px --h-tb:32px --w-side:172px` |

**明确不采用**：`hud.css:42-49` 的 `font-weight:900 !important` + `font-variation-settings:"wght" 900`。
在 600px 窗口、11–14px 字号下，900 字重会把中文糊成一块黑；而且 `!important` 会打穿所有局部覆盖。

### 2.3 `digitalsurgeons/toggles-switches` → 借鉴「属性级过渡」思路

**读过：仓库开头的 switch 结构（track / knob / state 三段式 CSS）**

现有 `BuffPage.vue` 的 `.sw-track` / `.sw-knob` 已经就是这个思路（背景色 + transform + box-shadow 各自过渡），
本轮只补两件事：
1. 把开关抽成全局组件类 `.sw` / `.sw-knob`（现在写死在 BuffPage 的 `<style>` 里，ToolsPage 的「机构」也需要同样的开关）；
2. 补 `@media (prefers-reduced-motion:reduce)` 分支——滑块直接 `transition:none` 归位，不滑。

不用它的原因：2016 年仓库，jQuery + 无框架，样式写死在 demo 页里，没有 token 体系也没有 reduced-motion。

---

## 3 本轮新增/改写的本地文件清单

| 文件 | 动作 | 说明 |
|---|---|---|
| `webapp/src/components/Icon.vue` | **新建** | 24×24 线性图标集，`name` 驱动，`currentColor` 描边，替换全部 emoji/文字字符/零散内联 SVG |
| `webapp/src/motion.js` | **新建** | `reduced` ref（借鉴 2.1）+ `stagger(idx, max)` 返回 CSS 变量值 |
| `webapp/src/style.css` | **重写** | 新 token 层 + 保留旧别名 + 组件类 + 动效系统 + reduced-motion 全量降级 |
| `webapp/tailwind.config.js` | **扩写** | 新增语义色/字号/圆角/间距 token，**旧 token 一个不删**（HANDOFF §8：未声明的 class 会静默回退黑色） |
| `webapp/src/App.vue` | **重写** | 32px 标题栏 + 导航指示器 + 状态胶囊 + 三个 SVG 窗口按钮；页面容器与切换动效 |
| `webapp/src/pages/ToolsPage.vue` | **重写模板+样式** | 战况条（大数字焦点）+ 左「机构」右「标定」两栏；`<script>` 业务逻辑**一行不改** |
| `webapp/src/pages/BuffPage.vue` | **重写模板+样式** | 牌谱左侧固定栏 + 右侧配给/牌位/剧本/流水；拖拽四态反馈；`<script>` 业务逻辑**一行不改** |
| `webapp/src/pages/SettingsPage.vue` | **重写模板+样式** | 作者条 + 分段 tab（快捷键/参数）；赞赏码弹层动效；`<script>` 业务逻辑**一行不改** |
| `webapp/src/assets/logo.svg` | **新建** | 抽象护盾/容器几何 Logo（用户拍板「不绑名字首字母」） |

**不改的文件**：`app/Program.cs`（宿主尺寸已是逻辑 DIP 600×400，见任务卡）、`server.py`、`build.bat/.ps1`、`store.js`（接口契约不变）、`HANDOFF.md`（收尾时只追加）。

---

## 4 证据缺口（如实声明）

- `G:\AI\_TOOLS` 整目录不存在 → `INVENTORY.md` / `scan_tools.py` / `recon.py` 全部缺失，
  `recon.py check` **无法执行**，其 7 项脚本判据改为人工对照 `RECON.md` 逐项核。
- `web_search` 工具报 401（DeepSeek API key 失效），检索全程改用 GitHub REST API（`Invoke-RestMethod`，无 token，10 req/min）。
- `recon.py check` 要求的「矩阵跑完 N/N」中，N 由 `recon.py plan` 生成；本机无脚本，
  改用「33 个查询词铺满六类」人工矩阵替代，逐条记录在 `RECON.md` §3，失败条目已重试补齐。
