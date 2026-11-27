<script setup>
import { ref, computed, onMounted, onBeforeUnmount, watch, nextTick } from 'vue'
import logoUrl from './assets/logo.svg'
import {
  game,
  toast,
  post,
  bindHost,
  loadSkills,
  connect,
  refresh,
  stateText,
  toastHold,
  toastRelease,
  toastDismiss,
} from './store.js'
import Icon from './components/Icon.vue'
import { reduced, stagger } from './motion.js'
import BuffPage from './pages/BuffPage.vue'
import ToolsPage from './pages/ToolsPage.vue'
import PlayersPage from './pages/PlayersPage.vue'
import SettingsPage from './pages/SettingsPage.vue'

/* 四个页面：功能1（数值/开关）· 玩家控制 · BUFF 编排 · 设置。文案按拍板保留原文 */
const PAGES = [
  { key: 'tools', label: '功能1', ico: 'sliders' },
  { key: 'players', label: '玩家控制', ico: 'user' },
  { key: 'buff', label: 'BUFF 编排', ico: 'layers' },
  { key: 'set', label: '设置', ico: 'cog' },
]

const active = ref('tools')

/* 导航指示条：量出当前 tab 的宽与偏移，用 transform 平滑滑过去（只动合成层） */
const segBtns = []
const indStyle = ref({ opacity: '0' })
let ro = null
function setSegBtn(el, i) {
  if (el) segBtns[i] = el
}
function moveInd() {
  const i = PAGES.findIndex((item) => item.key === active.value)
  const el = segBtns[i]
  if (!el) return
  indStyle.value = {
    width: el.offsetWidth + 'px',
    transform: 'translateX(' + el.offsetLeft + 'px)',
    opacity: '1',
  }
}
watch(active, () => nextTick(moveInd))

const link = computed(() => {
  if (!game.pid) return { cls: 'off', text: '未连接' }
  const b = game.battle || {}
  if (!b.inBattle) return { cls: 'wait', text: '等待对局' }
  if (b.live) return { cls: 'on', text: '对战中' }
  if (b.state === 2) return { cls: 'wait', text: '已结束' }
  return { cls: 'wait', text: stateText(b.state) }
})

function startDrag(e) {
  if (e.button === 0) post('drag')
}

let timer = null
let reTimer = null

onMounted(async () => {
  // 先把宿主通道接上：后面所有 api() 的回包都从这条监听走
  bindHost()
  await loadSkills()
  if (localStorage.getItem('buff_autoconnect') !== '0') await connect(true)
  else await refresh()
  // 状态本来就由宿主每 200ms 推过来，这里只做兜底：万一推送断了还能自愈
  timer = setInterval(() => {
    if (!document.hidden) refresh().catch(() => {})
  }, 2400)
  reTimer = setInterval(() => {
    if (!game.pid) connect(true).catch(() => {})
  }, 3000)
  nextTick(moveInd)
  if (window.ResizeObserver) {
    ro = new ResizeObserver(() => moveInd())
    if (segBtns[0]) ro.observe(segBtns[0].parentElement)
  }
  window.addEventListener('resize', moveInd)
  post('ready')
})

onBeforeUnmount(() => {
  clearInterval(timer)
  clearInterval(reTimer)
  window.removeEventListener('resize', moveInd)
  if (ro) ro.disconnect()
})
</script>

<template>
  <div class="app">
    <!-- 标题栏：整条是拖动区，内部控件各自 stop，避免拖窗口时误触 -->
    <header class="tb" @mousedown="startDrag">
      <img class="tb-logo" :src="logoUrl" alt="KGrdzz" draggable="false" />
      <span class="tb-name">KGrdzz</span>
      <span class="tb-sep"></span>

      <nav class="seg" @mousedown.stop>
        <span class="seg-ind" :style="[indStyle, { transitionDuration: reduced ? '0ms' : '' }]"></span>
        <button
          v-for="(p, pi) in PAGES"
          :key="p.key"
          :ref="(el) => setSegBtn(el, pi)"
          class="seg-btn"
          :class="{ on: active === p.key }"
          :style="{ animationDelay: stagger(pi, 26) + 'ms' }"
          type="button"
          @click="active = p.key"
        >
          <Icon :name="p.ico" :size="12" :w="1.7" />
          <span>{{ p.label }}</span>
        </button>
      </nav>

      <span class="tb-fill"></span>

      <span class="stat" :class="link.cls" @mousedown.stop>
        <i class="dot" :class="link.cls"></i>
        <span class="stat-txt">{{ link.text }}</span>
      </span>
      <span v-if="game.pid" class="stat pid mono" @mousedown.stop>PID {{ game.pid }}</span>

      <span class="tb-win" @mousedown.stop>
        <button class="wb" type="button" title="置顶" @click="post('pin')">
          <Icon name="pin" :size="13" :w="1.7" />
        </button>
        <button class="wb" type="button" title="最小化" @click="post('min')">
          <Icon name="min" :size="13" :w="1.7" />
        </button>
        <button class="wb wb-close" type="button" title="关闭" @click="post('close')">
          <Icon name="close" :size="13" :w="1.7" />
        </button>
      </span>
    </header>

    <!-- 四页常驻叠放：切页只切 .pg-on，滚动位置与组件状态都不重置 -->
    <section class="view">
      <ToolsPage :class="{ 'pg-on': active === 'tools' }" :active="active === 'tools'" />
      <PlayersPage :class="{ 'pg-on': active === 'players' }" :active="active === 'players'" />
      <BuffPage :class="{ 'pg-on': active === 'buff' }" :active="active === 'buff'" />
      <SettingsPage :class="{ 'pg-on': active === 'set' }" :active="active === 'set'" />
    </section>

    <transition name="toast">
      <div
        v-if="toast.show"
        class="toast"
        :class="toast.kind"
        title="点一下立即关闭"
        @mouseenter="toastHold"
        @mouseleave="toastRelease"
        @click="toastDismiss"
      >
        {{ toast.msg }}
      </div>
    </transition>
  </div>
</template>

<style>
.app {
  display: flex;
  width: 100%;
  height: 100%;
  flex-direction: column;
  overflow: hidden;
  background: var(--bg);
}

/* ── 标题栏：柔光玻璃（全窗口仅两处允许，另一处是弹层） ── */
.tb {
  position: relative;
  z-index: 20;
  display: flex;
  height: var(--titlebar-h);
  flex: none;
  align-items: center;
  gap: 6px;
  padding: 0 6px 0 10px;
  border-bottom: 1px solid var(--edge-soft);
  background: rgba(20, 24, 28, 0.88);
  backdrop-filter: blur(18px) saturate(1.12);
  -webkit-backdrop-filter: blur(18px) saturate(1.12);
}

/* 顶部 1px 柔光：玻璃边缘的受光面，不是渐变装饰 */
.tb::before {
  position: absolute;
  top: 0;
  right: 0;
  left: 0;
  height: 1px;
  background: rgba(255, 255, 255, 0.055);
  content: '';
  pointer-events: none;
}

.tb-logo {
  width: 18px;
  height: 18px;
  flex: none;
}

.tb-name {
  color: var(--t1);
  font-size: 13px;
  font-weight: 600;
  letter-spacing: 0.05em;
  white-space: nowrap;
}

/* 标题栏入场：三枚页签各错峰 26ms 落位，只跑一次 */
.seg .seg-btn {
  animation: rise var(--d-page) var(--e-out) both;
}

.tb-sep {
  width: 1px;
  height: 14px;
  flex: none;
  margin: 0 4px 0 2px;
  background: var(--edge);
}

.tb-fill {
  flex: 1;
  min-width: 6px;
}

/* ── 状态：文字 + 语义色圆点，不用胶囊套胶囊 ── */
.stat {
  display: inline-flex;
  flex: none;
  align-items: center;
  gap: 5px;
  height: 20px;
  padding: 0 7px;
  border-radius: var(--r-xs);
  color: var(--t3);
  font-size: var(--fs-xs);
  font-weight: 500;
  white-space: nowrap;
  transition: color var(--d-btn) var(--e-out), background-color var(--d-btn) var(--e-out);
}

.stat.pid {
  padding: 0 5px;
  color: var(--t3);
  font-size: 11px;
}

.stat.on {
  color: var(--t1);
}

.stat.wait {
  color: var(--t1);
}

/* ── 窗口按钮：统一线性图标，24×22 命中区 ── */
@media (max-width: 680px) {
  .stat.pid { display: none; }
  .tb-name { display: none; }
  .tb-sep { display: none; }
}
@media (max-width: 540px) {
  .stat { display: none; }
  .tb-logo { display: none; }
  .tb { gap: 2px; padding-left: 4px; padding-right: 4px; }
  .seg-btn { padding-left: 6px; padding-right: 6px; }
}

.tb-win {
  display: flex;
  flex: none;
  align-items: center;
  gap: 2px;
  margin-left: 2px;
}

.wb {
  display: grid;
  width: 24px;
  height: 22px;
  place-items: center;
  border-radius: var(--r-xs);
  color: var(--t3);
  transition: background-color var(--d-btn) var(--e-out), color var(--d-btn) var(--e-out);
}

.wb:hover {
  background: var(--s3);
  color: var(--t1);
}

.wb:active {
  background: var(--s4);
  transition-duration: 60ms;
}

.wb-close:hover {
  background: var(--danger-dim);
  color: var(--danger);
}

.wb-close:active {
  background: var(--danger);
  color: var(--acc-ink);
}

/* ── 页面容器 ── */
.view {
  position: relative;
  min-height: 0;
  flex: 1;
  overflow: hidden;
  background: var(--bg);
}

/* 三页常驻叠放（不用 display:none）：布局一次算完，切页只走合成层 */
.view > * {
  position: absolute;
  inset: 0;
  z-index: 1;
  opacity: 0;
  visibility: hidden;
  transform: translateY(6px);
  pointer-events: none;
  transition: opacity var(--d-page) var(--e-out), transform var(--d-page) var(--e-out),
    visibility 0s linear var(--d-page);
}

.view > *.pg-on {
  z-index: 2;
  opacity: 1;
  visibility: visible;
  transform: none;
  pointer-events: auto;
  transition: opacity var(--d-page) var(--e-out), transform var(--d-page) var(--e-out), visibility 0s;
}

/* 窄窗口先收掉次要信息，保证标题栏永不换行（窗口锁定 600，这里只是兜底） */
@media (max-width: 620px) {
  .stat.pid {
    display: none;
  }
}
</style>
