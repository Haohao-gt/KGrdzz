<script setup>
import { ref, computed, watch, onMounted, onBeforeUnmount, nextTick } from 'vue'
import { game, skills, tick, showToast, api, connect, refresh } from '../store.js'

const props = defineProps({ active: { type: Boolean, default: true } })

const q = ref('')
const filter = ref('ALL')
const active = ref(0)
const chosen = ref([null, null, null])
const stampIdx = ref(-1)
const dragSkill = ref(null)
const dragOver = ref('')
const listEl = ref(null)
const logEl = ref(null)
/* -1 = 没在编辑哪个槽位。原值是 0（旧界面里选择器常驻可见），
   现在选择器是点开才出现的浮层，常驻会把编排行和日志一直盖住。 */
const queueEdit = ref(-1)

/* ---------- 预设方案 ---------- */
function blankQueue() {
  return Array(9).fill(null)
}
function loadPresets() {
  try {
    const d = JSON.parse(localStorage.getItem('buff_presets_v2') || 'null')
    if (Array.isArray(d) && d.length) return d
  } catch (e) {
    /* ignore */
  }
  return [{ name: '方案 1', queue: blankQueue(), idx: 0 }]
}
const presets = ref(loadPresets())
const presetIdx = ref(0)
const auto = ref(localStorage.getItem('buff_auto') === '1')

const queue = computed({
  get: () => presets.value[presetIdx.value].queue,
  set: (v) => {
    presets.value[presetIdx.value].queue = v
  },
})
const qIndex = computed({
  get: () => presets.value[presetIdx.value].idx || 0,
  set: (v) => {
    presets.value[presetIdx.value].idx = v
  },
})

/* 方案槽位数＝一局能点几手；开了「无限选BUFF」之后手数是无限的，
   所以进度走到末尾不能停，要循环回第 1 手继续装填。 */
const PLAN_LEN = 9
const endlessOn = computed(
  () => !!(game.cheat && game.cheat.switches && game.cheat.switches.endless_pick),
)
function planCursor() {
  if (qIndex.value < PLAN_LEN) return qIndex.value
  return endlessOn.value ? qIndex.value % PLAN_LEN : -1
}
function stepPlan() {
  qIndex.value += 1
  if (qIndex.value < PLAN_LEN) {
    const nm = queue.value[qIndex.value - 1]
    showToast(`自动装填 ${qIndex.value}/${PLAN_LEN}：${nm ? nm.name : ''}`, 'ok')
    return
  }
  if (endlessOn.value) {
    qIndex.value = qIndex.value % PLAN_LEN
    showToast(`循环装填第 ${qIndex.value + 1}/${PLAN_LEN} 手（无限选BUFF）`, 'ok')
  } else {
    showToast(`方案已跑完 ${PLAN_LEN}/${PLAN_LEN}，下一局自动归零`, 'ok')
  }
}

watch(
  presets,
  (v) => {
    try {
      localStorage.setItem('buff_presets_v2', JSON.stringify(v))
    } catch (e) {
      /* ignore */
    }
  },
  { deep: true },
)
watch(auto, (v) => {
  try {
    localStorage.setItem('buff_auto', v ? '1' : '0')
  } catch (e) {
    /* ignore */
  }
})

function addPreset() {
  const n = presets.value.length + 1
  presets.value.push({ name: '方案 ' + n, queue: blankQueue(), idx: 0 })
  presetIdx.value = presets.value.length - 1
}
function delPreset() {
  if (presets.value.length <= 1) return
  presets.value.splice(presetIdx.value, 1)
  presetIdx.value = Math.min(presetIdx.value, presets.value.length - 1)
}
function renamePreset() {
  const p = presets.value[presetIdx.value]
  const name = window.prompt('方案名称', p.name)
  if (name && name.trim()) p.name = name.trim().slice(0, 8)
}
function clearQueue() {
  presets.value[presetIdx.value].queue = blankQueue()
  presets.value[presetIdx.value].idx = 0
}

/* ---------- 列表 ---------- */
const tabs = [
  { key: 'ALL', label: '全部' },
  { key: '随机BUFF', label: '增益' },
  { key: '主动技能', label: '主动' },
  { key: '特殊/局外', label: '特殊' },
]
const roman = ['Ⅰ', 'Ⅱ', 'Ⅲ']

const filtered = computed(() => {
  const s = q.value.trim().toLowerCase()
  return skills.value
    .filter((x) => {
      if (filter.value !== 'ALL' && x.cat !== filter.value) return false
      if (!s) return true
      return x.name.toLowerCase().includes(s) || String(x.id).includes(s)
    })
    .slice()
    .sort((a, b) => a.name.localeCompare(b.name, 'zh-Hans-CN'))
})

const catKey = (cat) => (cat === '主动技能' ? 'active' : cat === '特殊/局外' ? 'special' : 'buff')
const catCls = (k) =>
  k === 'active'
    ? 'bg-[#1f4059]'
    : k === 'special'
      ? 'bg-[#372a4d]'
      : 'bg-[#41341f]'
const target = (i) => chosen.value[i] || (game.cards ? game.cards[i] : null)
const initial = (s) => (s ? s.name.replace(/^[-\s]+/, '').charAt(0) : '?')

function onDragStart(e, s) {
  dragSkill.value = s
  try {
    e.dataTransfer.setData('text/plain', String(s.id))
    e.dataTransfer.effectAllowed = 'copy'
  } catch (err) {
    /* ignore */
  }
}

function onDropCard(i) {
  if (!dragSkill.value) return
  chosen.value[i] = dragSkill.value
  active.value = i
  stampIdx.value = i
  setTimeout(() => {
    stampIdx.value = -1
  }, 240)
  showToast(`卡 ${i + 1} → ${dragSkill.value.name}`, 'ok')
  dragSkill.value = null
  dragOver.value = ''
}

const slotDrag = ref(null)
let slotPending = null

function onSlotMouseDown(e, i) {
  if (e.button !== 0) return
  if (!queue.value[i]) {
    queueEdit.value = i
    return
  }
  slotPending = { i, x: e.clientX, y: e.clientY }
  window.addEventListener('mousemove', onSlotMouseMove)
  window.addEventListener('mouseup', onSlotMouseUp, { once: true })
}

function onSlotMouseMove(e) {
  if (!slotPending) return
  const dx = e.clientX - slotPending.x
  const dy = e.clientY - slotPending.y
  if (!slotDrag.value && Math.hypot(dx, dy) < 4) return
  const sk = queue.value[slotPending.i]
  if (!sk) return
  slotDrag.value = { from: slotPending.i, x: e.clientX, y: e.clientY, skill: sk }
}

function swapSlots(a, b) {
  if (a === b) return
  const t = queue.value[a]
  queue.value[a] = queue.value[b]
  queue.value[b] = t
  showToast(`第 ${a + 1} 位与第 ${b + 1} 位已交换`, 'ok')
}

function onSlotMouseUp(e) {
  window.removeEventListener('mousemove', onSlotMouseMove)
  if (slotDrag.value) {
    const el = document.elementFromPoint(e.clientX, e.clientY)
    const node = el && el.closest ? el.closest('[data-slot]') : null
    if (node) {
      const to = Number(node.getAttribute('data-slot'))
      if (!Number.isNaN(to)) swapSlots(slotDrag.value.from, to)
    }
    slotDrag.value = null
  } else if (slotPending) {
    queueEdit.value = slotPending.i
  }
  slotPending = null
}

function onDropQueue(i) {
  if (!dragSkill.value) return
  queue.value[i] = dragSkill.value
  showToast(`方案「${presets.value[presetIdx.value].name}」第 ${i + 1} 位 → ${dragSkill.value.name}`, 'ok')
  dragSkill.value = null
  dragOver.value = ''
}

function clearQueueSlot(i) {
  queue.value[i] = null
}

function assignToQueueEdit(s) {
  queue.value[queueEdit.value] = s
  showToast(`方案「${presets.value[presetIdx.value].name}」第 ${queueEdit.value + 1} 位 → ${s.name}`, 'ok')
}

/* ---------- 真实选卡 ----------
   后端把「玩家点的那张卡」直接派给英雄（跳过引擎的 6 手槽位上限），
   所以只要开关打开，点第 7、8、9……手都真的会长技能。
   这里只做状态展示和「换卡」：卡池就 18 条，点一下把这一手三张都换成它。 */
/* 跳板诊断：调用数 = 选卡函数入口被拦了几次；落地数 = 真的解出 cfg 建了技能；
   两者差得多说明卡点没走到（或卡池窗口对不上），常见于「牌在但点了不加」。 */
const pickTitle = computed(() => {
  const p = pick.value || {}
  return '调用 ' + (p.calls || 0) + ' · 落地 ' + (p.count || 0) + ' · 失败 ' + (p.fails || 0)
    + ' · 卡池 ' + (p.lastCount || 0) + ' · 最后卡号 ' + (p.lastCard || 0) + ' · idx ' + (p.lastIdx || 0)
})

const pickOn = computed(
  () => !!(game.cheat && game.cheat.switches && game.cheat.switches.skill_pick),
)
const pick = ref({ armed: false, count: 0, fails: 0, selSize: 0 })
const pool = ref([])
const poolOpen = ref(false)
const poolBusy = ref(false)
let pickAt = 0

async function loadPick(force) {
  if (!game.connected) return
  const now = Date.now()
  if (!force && now - pickAt < 1100) return
  pickAt = now
  const d = await api('/api/skill/cards')
  if (!d || !d.ok) return
  pool.value = d.plans || []
  if (d.pick) pick.value = d.pick
}

async function openPool() {
  poolOpen.value = true
  await loadPick(true)
}

async function forceCard(p) {
  if (poolBusy.value) return
  poolBusy.value = true
  try {
    const d = await api('/api/skill/cards/set', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ slots: [p.index, p.index, p.index] }),
    })
    showToast(d.msg || '已换卡', d.ok ? 'ok' : 'err')
    if (d.ok) await loadPick(true)
  } finally {
    poolBusy.value = false
  }
}

/* ---------- 装填 ---------- */
async function applyIds(ids) {
  const d = await api('/api/apply', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ slots: ids, hold: Number(localStorage.getItem('buff_hold') || 120) }),
  })
  showToast(d.msg, d.ok ? 'ok' : 'err')
  return d.ok
}

async function apply() {
  const slots = chosen.value.map((s) => (s ? s.id : null))
  if (!slots.some(Boolean)) {
    showToast('先给至少一个卡位选择技能', 'err')
    return
  }
  await applyIds(slots)
  await refresh()
}

async function manualRead() {
  chosen.value = [null, null, null]
  if (!game.connected) {
    const ok = await connect(false)
    if (ok) showToast('已连接，已读取当前手牌', 'ok')
    return
  }
  await refresh()
  showToast('已重新读取当前手牌', 'ok')
}

async function onAutoChange(e) {
  auto.value = e.target.checked
  if (!auto.value) return
  const cur = planCursor()
  if (cur < 0) {
    showToast('当前方案已全部完成', 'err')
    return
  }
  const sk = queue.value[cur]
  if (!sk) {
    showToast('当前方案这一位还没设置技能', 'err')
    return
  }
  if (!game.connected || !game.cards || game.cards.length !== 3) {
    showToast('等待出卡后自动装填', 'ok')
    return
  }
  const ok = await applyIds([sk.id, sk.id, sk.id])
  if (ok) {
    qIndex.value = cur
    stepPlan()
  }
}

/* ---------- 刷新后逻辑（轮询由 App 统一驱动） ---------- */
let lastCount = -1
let prevArmed = 0
let autoDoneFor = -1
let lastSig = ''
let planLvl = -1

/* 方案进度指针走到 9 就再也不会装填了，必须给一个能重来的口子 */
function resetPlan(reason) {
  if (qIndex.value === 0) return
  qIndex.value = 0
  autoDoneFor = -1
  showToast(`${reason}：方案进度已归零`, 'ok')
}

async function afterRefresh() {
  const st = game

  if (prevArmed > 0 && (st.armed || 0) === 0 && chosen.value.some(Boolean)) {
    chosen.value = [null, null, null]
    showToast('装填窗口已结束，未点卡', 'err')
  }
  prevArmed = st.armed || 0

  const lvl = st.level || 0
  // 新对局（从大厅进入，或等级回落）→ 方案进度归零，否则上一局跑满的 9/9 会一直卡住
  if (lvl > 0 && (planLvl === 0 || (planLvl > 0 && lvl < planLvl))) resetPlan('新对局')
  planLvl = lvl
  if (lvl !== lastCount) {
    if (lastCount !== -1) {
      chosen.value = [null, null, null]
      showToast('新一手牌', 'ok')
    }
    lastCount = lvl
  }

  const cur = planCursor()
  if (
    auto.value &&
    lvl > 0 &&
    st.cards &&
    st.cards.length === 3 &&
    cur >= 0 &&
    queue.value[cur] &&
    autoDoneFor !== lvl
  ) {
    const sk = queue.value[cur]
    const ok = await applyIds([sk.id, sk.id, sk.id])
    if (ok) {
      autoDoneFor = lvl
      qIndex.value = cur
      stepPlan()
    }
  }

  const sig = (st.cards || []).map((x) => x.cfg).join(',') + '@' + st.level
  if (sig !== lastSig && st.cards && st.cards.length === 3) lastSig = sig

  // 只在自己停在底部时跟随新日志，往上翻看历史时不要被拽回去
  if (pickOn.value || poolOpen.value) loadPick(false).catch(() => {})

  const el = logEl.value
  const stick = el ? el.scrollHeight - el.scrollTop - el.clientHeight < 60 : false
  await nextTick()
  if (stick && logEl.value) logEl.value.scrollTop = logEl.value.scrollHeight
}

watch(tick, afterRefresh)

function onKey(e) {
  if (!props.active) return
  if (e.key === 'F1') {
    e.preventDefault()
    apply()
  }
  if (e.key === '1' || e.key === '2' || e.key === '3') active.value = Number(e.key) - 1
  if (e.key === 'Escape') chosen.value[active.value] = null
}

watch([q, filter], () => {
  if (listEl.value) listEl.value.scrollTop = 0
})

onMounted(() => {
  if (listEl.value) listEl.value.scrollTop = 0
  window.addEventListener('keydown', onKey)
})

onBeforeUnmount(() => {
  window.removeEventListener('keydown', onKey)
})
</script>

<template>
  <div class="bp">
    <!-- ── 左：技能库 ── -->
    <aside class="pane bp-lib">
      <div class="pane-hd">
        <span class="hd-title">技能库</span>
        <span class="hd-fill"></span>
        <span class="hd-meta">{{ filtered.length }}</span>
      </div>

      <div class="lib-search">
        <span class="field">
          <Icon name="search" :size="12" :w="1.7" />
          <input v-model="q" class="inp" type="text" placeholder="搜索技能 / ID" />
        </span>
      </div>

      <div class="lib-tabs">
        <button
          v-for="t in tabs"
          :key="t.key"
          class="lib-tab"
          :class="{ on: filter === t.key }"
          type="button"
          @click="filter = t.key"
        >
          {{ t.label }}
        </button>
      </div>

      <div ref="listEl" class="lib-list">
        <button
          v-for="s in filtered"
          :key="s.id"
          class="lib-item"
          type="button"
          draggable="true"
          @dragstart="onDragStart($event, s)"
          @dblclick="assignToQueueEdit(s)"
        >
          <span class="cat" :class="'cat-' + catKey(s.cat)">
            <img v-if="s.icon" :src="s.icon" alt="" />
            <template v-else>{{ initial(s) }}</template>
          </span>
          <span class="lib-name">{{ s.name }}</span>
          <span v-if="s.lv" class="lib-lv">L{{ s.lv }}</span>
        </button>
        <div v-if="!filtered.length" class="log-empty">没有匹配的技能</div>
      </div>

      <div class="lib-foot">
        <span>拖到卡位 / 队列</span>
        <span class="kbd">F1</span>
        <span>装填</span>
      </div>
    </aside>

    <!-- ── 右：编排 ── -->
    <main class="bp-main">
      <div class="alloc">
        <span class="alloc-k">本局配给</span>
        <span class="alloc-line"></span>
        <span class="alloc-v mono">LV {{ game.level }}</span>
        <i class="dot" :class="game.connected ? 'on' : game.pid ? 'wait' : 'off'"></i>
        <span class="alloc-st">{{ game.connected ? '对局中' : game.pid ? '等待对局' : '未连接' }}</span>
      </div>

      <!-- 三个卡位：本页视觉重心，圆盘比正文大 3 倍 -->
      <div class="cards">
        <div
          v-for="i in 3"
          :key="i"
          class="card"
          :class="{
            on: active === i - 1,
            over: dragOver === 'card-' + (i - 1),
            filled: !!chosen[i - 1],
            stamp: stampIdx === i - 1,
          }"
          @dragover.prevent="dragOver = 'card-' + (i - 1)"
          @dragleave="dragOver = ''"
          @drop.prevent="onDropCard(i - 1)"
          @click="active = i - 1"
        >
          <span class="card-no">{{ roman[i - 1] }}</span>
          <span class="orb" :class="'cat-' + (target(i - 1) ? catKey(target(i - 1).cat) : 'none')">
            <img v-if="target(i - 1) && target(i - 1).icon" :src="target(i - 1).icon" alt="" />
            <template v-else-if="target(i - 1)">{{ initial(target(i - 1)) }}</template>
            <Icon v-else name="plus" :size="14" :w="1.6" />
          </span>
          <span class="card-name">{{ target(i - 1) ? target(i - 1).name : '空位' }}</span>
          <span class="card-st">{{ chosen[i - 1] ? '已替换' : active === i - 1 ? '当前' : '待指定' }}</span>
        </div>
      </div>

      <!-- 预设方案 + 9 槽 -->
      <div class="pane plan">
        <div class="plan-hd">
          <span class="plan-k">预设方案</span>
          <div class="plan-chips">
            <button
              v-for="(p, pi) in presets"
              :key="pi"
              class="pchip"
              :class="{ on: presetIdx === pi }"
              type="button"
              @click="presetIdx = pi"
            >
              {{ p.name }}
            </button>
          </div>
          <span class="tb-mini"></span>
          <button class="btn btn-ico btn-ghost" type="button" title="新建方案" @click="addPreset">
            <Icon name="plus" :size="12" :w="1.8" />
          </button>
          <button class="btn btn-ico btn-ghost" type="button" title="重命名当前方案" @click="renamePreset">
            <Icon name="pencil" :size="12" :w="1.7" />
          </button>
          <button class="btn btn-ico btn-ghost" type="button" title="删除当前方案" @click="delPreset">
            <Icon name="trash" :size="12" :w="1.7" />
          </button>
          <button class="btn btn-ico btn-ghost" type="button" title="方案进度归零" @click="clearQueue">
            <Icon name="reset" :size="12" :w="1.7" />
          </button>
        </div>

        <div class="slots">
          <button
            v-for="n in 9"
            :key="n"
            class="slot"
            :data-slot="n - 1"
            :class="{
              on: queueEdit === n - 1,
              over: dragOver === 'queue-' + (n - 1),
              done: n - 1 < qIndex,
              dragging: slotDrag && slotDrag.from === n - 1,
            }"
            :title="queue[n - 1] ? queue[n - 1].name : '空位'"
            type="button"
            @mousedown.prevent="onSlotMouseDown($event, n - 1)"
            @dragover.prevent="dragOver = 'queue-' + (n - 1)"
            @dragleave="dragOver = ''"
            @drop.prevent="onDropQueue(n - 1)"
            @contextmenu.prevent="clearQueueSlot(n - 1)"
          >
            <img v-if="queue[n - 1] && queue[n - 1].icon" :src="queue[n - 1].icon" alt="" />
            <template v-else-if="queue[n - 1]">{{ initial(queue[n - 1]) }}</template>
            <span v-else class="slot-no">{{ n }}</span>
          </button>
          <span class="slots-prog mono" :class="{ full: qIndex >= 9 }">{{ qIndex }}/9</span>
        </div>

        <!-- 点空槽就地选技能：搜索与分类沿用左侧技能库，不另开一套状态 -->
        <div v-if="queueEdit >= 0" class="slot-edit" @mousedown.stop>
          <div class="se-hd">
            <span class="se-k">第 {{ queueEdit + 1 }} 位</span>
            <span class="se-cur">{{ queue[queueEdit] ? queue[queueEdit].name : '未设置' }}</span>
            <span class="hd-fill"></span>
            <button
              v-if="queue[queueEdit]"
              class="btn se-btn"
              type="button"
              @click="clearQueueSlot(queueEdit); queueEdit = -1"
            >
              清空
            </button>
            <button class="btn se-btn" type="button" @click="queueEdit = -1">关闭</button>
          </div>
          <span class="field se-search">
            <Icon name="search" :size="12" :w="1.7" />
            <input v-model="q" class="inp" type="text" placeholder="搜索技能 / ID" />
          </span>
          <div class="se-list">
            <button
              v-for="s in filtered"
              :key="s.id"
              class="se-item"
              type="button"
              @click="assignToQueueEdit(s); queueEdit = -1"
            >
              <span class="cat" :class="'cat-' + catKey(s.cat)">
                <img v-if="s.icon" :src="s.icon" alt="" />
                <template v-else>{{ initial(s) }}</template>
              </span>
              <span class="se-name">{{ s.name }}</span>
            </button>
            <div v-if="!filtered.length" class="log-empty">没有匹配的技能</div>
          </div>
        </div>
      </div>

      <!-- 操作行 -->
      <div class="ops">
        <button class="btn btn-primary" type="button" @click="apply">
          <Icon name="hand" :size="12" :w="1.7" />
          <span>装填到手牌</span>
          <span class="kbd">F1</span>
        </button>
        <button class="btn" type="button" @click="manualRead">
          <Icon name="download" :size="12" :w="1.7" />
          <span>读取</span>
        </button>
        <button class="btn" type="button" @click="clearQueue">
          <Icon name="reset" :size="12" :w="1.7" />
          <span>清空</span>
        </button>
        <label class="auto">
          <input class="vh" type="checkbox" :checked="auto" @change="onAutoChange" />
          <span class="switch" :class="{ on: auto }"></span>
          <span class="auto-t">逐级自动</span>
        </label>
      </div>

      <!-- 运行记录 -->
      <div class="pane logpane">
        <div class="pane-hd">
          <span class="hd-title">运行记录</span>
          <span class="hd-fill"></span>
          <span class="hd-meta">{{ game.logs.length }} 条</span>
        </div>
        <div ref="logEl" class="log">
          <div v-if="!game.logs.length" class="log-empty">
            连接游戏并进入对局后，这里显示运行记录。
          </div>
          <div
            v-for="(l, li) in game.logs"
            :key="li"
            :class="{
              'lg-warn': /失败|错误|找不到|未就绪|跳过/.test(l),
              'lg-ok': /完成|成功|已写入|已应用|已连接|已装填/.test(l),
            }"
          >
            {{ l }}
          </div>
        </div>
      </div>

      <div class="statusline">
        <span class="st-k">角色</span>
        <span class="st-v">{{ game.hero || '—' }}</span>
        <span class="st-sep"></span>
        <span class="st-k">手牌</span>
        <span class="st-v mono">{{ game.cards.length }}/3</span>
        <span class="st-sep"></span>
        <span v-if="game.armed > 0" class="armed">
          <i class="dot busy"></i>已装填 · {{ game.armed }}s
        </span>
        <template v-if="pickOn">
          <span class="st-sep"></span>
          <span class="st-k">无限槽位</span>
          <span class="st-v mono" :title="pickTitle">
            已落地 {{ pick.count }} 手<template v-if="pick.fails"> · 失败 {{ pick.fails }}</template>
            <template v-if="pick.calls"> · 调用 {{ pick.calls }}</template>
          </span>
          <button class="btn btn-mini" type="button" @click="openPool">换卡</button>
        </template>
        <span class="st-fill"></span>
        <span class="st-v">{{ game.mapReady ? '配置就绪' : '索引 ' + (game.mapProgress || 0) + '%' }}</span>
      </div>
    </main>

    <!-- 卡池：点一条就把这一手的三个位置全换成它 -->
    <div v-if="poolOpen" class="poolwrap" @click.self="poolOpen = false">
      <div class="poolbox">
        <div class="poolhd">
          <span class="pooltitle">卡池 · 点一下三张都换成它</span>
          <span class="poolfill"></span>
          <span class="pooln mono">{{ pool.length }}</span>
          <button class="btn btn-mini" type="button" @click="poolOpen = false">关闭</button>
        </div>
        <div class="poollist">
          <button
            v-for="p in pool"
            :key="p.index"
            class="poolrow"
            type="button"
            :disabled="poolBusy"
            @click="forceCard(p)"
          >
            <span class="poolidx mono">{{ p.index }}</span>
            <span class="pooltext">{{ p.text || '（读不到名称）' }}</span>
          </button>
          <div v-if="!pool.length" class="poolempty">进对局、连上游戏之后才有卡池</div>
        </div>
      </div>
    </div>

    <!-- 拖动中的槽位浮层：跟随指针，拖过 4px 才出现 -->
    <div
      v-if="slotDrag"
      class="slot-ghost"
      :style="{ left: slotDrag.x + 'px', top: slotDrag.y + 'px' }"
    >
      <img v-if="slotDrag.skill.icon" :src="slotDrag.skill.icon" alt="" />
      <template v-else>{{ initial(slotDrag.skill) }}</template>
    </div>
  </div>
</template>

<style scoped>
/* ── 卡池浮层 ── */
.poolwrap {
  position: fixed;
  z-index: 40;
  display: grid;
  inset: 0;
  place-items: center;
  background: rgba(9, 11, 13, 0.66);
}

.poolbox {
  display: flex;
  width: min(520px, 84vw);
  max-height: min(560px, 76vh);
  flex-direction: column;
  overflow: hidden;
  border: 1px solid var(--edge);
  border-radius: var(--r-lg);
  background: var(--s1);
  box-shadow: var(--sh-float);
}

.poolhd {
  display: flex;
  height: 30px;
  flex: none;
  align-items: center;
  padding: 0 var(--sp-2);
  border-bottom: 1px solid var(--edge-soft);
  gap: var(--sp-2);
}

.pooltitle {
  color: var(--t2);
  font-size: var(--fs-xs);
}

.poolfill {
  flex: 1;
}

.pooln {
  color: var(--t3);
  font-size: var(--fs-xs);
}

.poollist {
  min-height: 0;
  flex: 1;
  overflow-y: auto;
  padding: 3px;
}

.poolrow {
  display: flex;
  width: 100%;
  height: 26px;
  align-items: center;
  border: 0;
  border-radius: var(--r-xs);
  padding: 0 var(--sp-2);
  background: transparent;
  color: var(--t2);
  cursor: pointer;
  font: inherit;
  font-size: var(--fs-xs);
  gap: var(--sp-2);
  text-align: left;
}

.poolrow:hover {
  background: var(--s2);
  color: var(--t1);
}

.poolidx {
  width: 22px;
  flex: none;
  color: var(--t3);
  text-align: right;
}

.pooltext {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.btn-mini {
  height: 22px;
  flex: none;
  padding: 0 7px;
  font-size: var(--fs-xs);
}

.poolempty {
  padding: var(--sp-3);
  color: var(--t3);
  font-size: var(--fs-xs);
  text-align: center;
}

.bp {
  display: flex;
  height: 100%;
  gap: var(--sp-2);
  padding: var(--sp-2);
}

/* ── 技能库 ── */
.bp-lib {
  width: 176px;
  flex: none;
}

.lib-search {
  flex: none;
  padding: var(--sp-2) var(--sp-2) 0;
}

.lib-search .field {
  width: 100%;
  gap: 5px;
}

.lib-tabs {
  display: grid;
  flex: none;
  grid-template-columns: repeat(4, 1fr);
  gap: 2px;
  padding: var(--sp-2) var(--sp-2) 6px;
}

.lib-tab {
  height: 22px;
  border: 1px solid transparent;
  border-radius: var(--r-xs);
  color: var(--t3);
  font-size: var(--fs-xs);
  transition: color var(--d-btn) var(--e-out), background-color var(--d-btn) var(--e-out),
    border-color var(--d-btn) var(--e-out);
}

.lib-tab:hover {
  background: var(--s2);
  color: var(--t2);
}

.lib-tab.on {
  border-color: var(--acc-line);
  background: var(--acc-dim);
  color: var(--acc-hi);
  font-weight: 600;
}

.lib-list {
  display: flex;
  min-height: 0;
  flex: 1;
  flex-direction: column;
  gap: 1px;
  overflow-y: auto;
  padding: 0 4px 4px;
  -webkit-mask-image: linear-gradient(to bottom, #000 calc(100% - 14px), transparent 100%);
  mask-image: linear-gradient(to bottom, #000 calc(100% - 14px), transparent 100%);
}

.lib-item {
  display: flex;
  flex: none;
  align-items: center;
  gap: 6px;
  height: 28px;
  padding: 0 5px;
  border: 1px solid transparent;
  border-radius: var(--r-sm);
  color: var(--t2);
  font-size: var(--fs-xs);
  text-align: left;
  transition: background-color var(--d-btn) var(--e-out), border-color var(--d-btn) var(--e-out),
    color var(--d-btn) var(--e-out);
}

.lib-item:hover {
  background: var(--s2);
  border-color: var(--edge-soft);
  color: var(--t1);
}

.lib-item:active {
  cursor: grabbing;
  transition-duration: 60ms;
}

.lib-name {
  flex: 1;
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.lib-lv {
  flex: none;
  color: var(--t3);
  font-family: var(--ff-mono);
  font-size: 11px;
}

/* 分类色：只用在图标底盘，不涂满整行 */
.cat {
  display: grid;
  width: 20px;
  height: 20px;
  flex: none;
  place-items: center;
  overflow: hidden;
  border-radius: var(--r-pill);
  color: var(--t2);
  font-size: 11px;
  font-weight: 600;
}

.cat img {
  width: 100%;
  height: 100%;
  object-fit: cover;
}

.cat-buff {
  background: rgba(210, 160, 83, 0.16);
  color: #d2a053;
}

.cat-active {
  background: rgba(78, 143, 208, 0.16);
  color: var(--acc-hi);
}

.cat-special {
  background: rgba(139, 123, 184, 0.18);
  color: #a99bd0;
}

.cat-none {
  border: 1px dashed var(--s4);
  background: transparent;
  color: var(--t3);
}

.lib-foot {
  display: flex;
  height: 22px;
  flex: none;
  align-items: center;
  gap: 4px;
  padding: 0 var(--sp-2);
  border-top: 1px solid var(--edge-soft);
  color: var(--t3);
  font-size: 11px;
}

/* ── 右侧编排 ── */
.bp-main {
  display: flex;
  min-width: 0;
  flex: 1;
  flex-direction: column;
  gap: 6px;
}

.alloc {
  display: flex;
  height: 24px;
  flex: none;
  align-items: center;
  gap: 6px;
}

.alloc-k {
  color: var(--t3);
  font-size: var(--fs-xs);
  letter-spacing: 0.06em;
}

.alloc-line {
  height: 1px;
  flex: 1;
  background: var(--edge-soft);
}

.alloc-v {
  color: var(--t2);
  font-size: var(--fs-xs);
}

.alloc-st {
  color: var(--t2);
  font-size: var(--fs-xs);
}

/* ── 三个卡位 ── */
.cards {
  display: grid;
  flex: none;
  grid-template-columns: repeat(3, 1fr);
  gap: 6px;
}

.card {
  position: relative;
  display: flex;
  height: 74px;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  gap: 1px;
  padding: 6px 6px 4px;
  border: 1px solid var(--edge-soft);
  border-radius: var(--r);
  background: var(--s1);
  cursor: pointer;
  transition: border-color var(--d-sw) var(--e-out), background-color var(--d-sw) var(--e-out),
    transform var(--d-sw) var(--e-out);
}

.card:hover {
  border-color: var(--edge-strong);
  background: var(--s2);
}

.card.on {
  border-color: var(--acc-line);
  background: var(--s2);
}

/* 拖拽悬停：换虚线 + 强调底色，是「可以放」的唯一强提示 */
.card.over {
  border-color: var(--acc);
  border-style: dashed;
  background: var(--acc-dim);
}

.card.stamp {
  animation: stamp 240ms var(--e-out);
}

.card-no {
  position: absolute;
  top: 4px;
  left: 7px;
  color: var(--t3);
  font-size: var(--fs-xs);
  font-weight: 600;
}

.orb {
  display: grid;
  width: 28px;
  height: 28px;
  flex: none;
  place-items: center;
  overflow: hidden;
  border: 1px solid var(--edge-soft);
  border-radius: var(--r-pill);
  background: var(--input);
  color: var(--t3);
  font-size: 13px;
  font-weight: 600;
  transition: border-color var(--d-sw) var(--e-out), background-color var(--d-sw) var(--e-out);
}

.orb img {
  width: 100%;
  height: 100%;
  object-fit: cover;
}

.card-name {
  max-width: 100%;
  flex: none;
  overflow: hidden;
  color: var(--t1);
  font-size: var(--fs-xs);
  font-weight: 500;
  line-height: 14px;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.card-st {
  flex: none;
  color: var(--t3);
  font-size: 11px;
  line-height: 14px;
  transition: color var(--d-sw) var(--e-out);
}

.card.on .card-st {
  color: var(--acc-hi);
}

/* ── 预设方案 ── */
.plan {
  position: relative;
  flex: none;
}

/* 点开槽位后的就地选择器：浮在操作行/日志之上，不改动页面高度 */
.slot-edit {
  position: absolute;
  z-index: 24;
  top: 26px;
  right: var(--sp-2);
  left: var(--sp-2);
  max-height: 190px;
  display: flex;
  flex-direction: column;
  gap: 5px;
  padding: 6px;
  border: 1px solid var(--edge-strong);
  border-radius: var(--r);
  background: var(--s1);
  box-shadow: var(--sh-float);
}

.se-hd {
  display: flex;
  align-items: center;
  gap: 5px;
}

.se-k {
  color: var(--t1);
  font-size: var(--fs-xs);
  font-weight: 600;
}

.se-cur {
  max-width: 116px;
  overflow: hidden;
  color: var(--t3);
  font-size: var(--fs-xs);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.se-btn {
  height: 20px;
  flex: none;
  padding: 0 6px;
}

.se-search {
  width: 100%;
}

.se-list {
  display: grid;
  min-height: 0;
  flex: 1;
  grid-template-columns: 1fr 1fr;
  gap: 1px 2px;
  align-content: start;
  overflow-y: auto;
}

.se-item {
  display: flex;
  height: 24px;
  flex: none;
  align-items: center;
  gap: 6px;
  padding: 0 5px;
  border: 1px solid transparent;
  border-radius: var(--r-sm);
  color: var(--t2);
  font-size: var(--fs-xs);
  text-align: left;
  transition: background-color var(--d-btn) var(--e-out), border-color var(--d-btn) var(--e-out),
    color var(--d-btn) var(--e-out);
}

.se-item:hover {
  border-color: var(--edge-soft);
  background: var(--s3);
  color: var(--t1);
}

.se-name {
  flex: 1;
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.plan-hd {
  display: flex;
  height: 26px;
  flex: none;
  align-items: center;
  gap: 4px;
  padding: 0 4px 0 var(--sp-2);
  border-bottom: 1px solid var(--edge-soft);
}

.plan-k {
  flex: none;
  color: var(--t2);
  font-size: var(--fs-xs);
  font-weight: 600;
}

.plan-chips {
  display: flex;
  min-width: 0;
  flex: 1;
  gap: 3px;
  overflow-x: auto;
  scrollbar-width: none;
}

.plan-chips::-webkit-scrollbar {
  height: 0;
}

.pchip {
  height: 18px;
  flex: none;
  max-width: 74px;
  overflow: hidden;
  padding: 0 6px;
  border: 1px solid transparent;
  border-radius: var(--r-xs);
  color: var(--t3);
  font-size: var(--fs-xs);
  text-overflow: ellipsis;
  white-space: nowrap;
  transition: color var(--d-btn) var(--e-out), background-color var(--d-btn) var(--e-out),
    border-color var(--d-btn) var(--e-out);
}

.pchip:hover {
  background: var(--s2);
  color: var(--t2);
}

.pchip.on {
  border-color: var(--acc-line);
  background: var(--acc-dim);
  color: var(--acc-hi);
}

.tb-mini {
  width: 1px;
  height: 12px;
  flex: none;
  background: var(--edge);
}

.plan .btn-ico {
  width: 20px;
  height: 20px;
}

.slots {
  display: grid;
  grid-template-columns: repeat(9, minmax(0, 1fr)) 30px;
  align-items: center;
  gap: 4px;
  padding: 6px var(--sp-2);
}

.slot {
  position: relative;
  display: grid;
  width: 100%;
  height: auto;
  min-width: 0;
  min-height: 0;
  aspect-ratio: 1;
  place-items: center;
  overflow: hidden;
  border: 1px solid var(--edge-soft);
  border-radius: var(--r-sm);
  background: var(--input);
  color: var(--t3);
  transition: border-color var(--d-sw) var(--e-out), background-color var(--d-sw) var(--e-out),
    color var(--d-sw) var(--e-out);
}

.slot img {
  position: absolute;
  inset: 0;
  width: 100%;
  height: 100%;
  object-fit: contain;
}

.slot-no {
  font-family: var(--ff-mono);
  font-size: var(--fs-xs);
}

.slot:hover {
  border-color: var(--edge-strong);
  background: var(--s2);
}

.slot.on {
  border-color: var(--acc-line);
  background: var(--acc-dim);
  color: var(--acc-hi);
}

.slot.over {
  border-color: var(--acc);
  border-style: dashed;
  background: var(--acc-dim);
}

.slot.done {
  border-color: rgba(79, 174, 132, 0.34);
}

.slot.done .slot-no {
  color: var(--ok);
}

/* 拖动中的源槽位：半透明占位，避免「原地消失」的跳变 */
.slot.dragging {
  opacity: 0.35;
}

.slots-prog {
  flex: none;
  width: 30px;
  color: var(--t3);
  font-size: var(--fs-xs);
  text-align: right;
  transition: color var(--d-sw) var(--e-out);
}

.slots-prog.full {
  color: var(--warn);
}

/* ── 操作行 ── */
.ops {
  display: flex;
  height: 30px;
  flex: none;
  align-items: center;
  gap: 4px;
}

.ops .btn {
  height: 26px;
}

.ops .btn-primary {
  flex: none;
}

.ops .kbd {
  height: 14px;
  border-bottom-width: 1px;
  background: rgba(6, 17, 26, 0.16);
  border-color: rgba(6, 17, 26, 0.28);
  color: rgba(6, 17, 26, 0.8);
}

.auto {
  display: inline-flex;
  flex: none;
  align-items: center;
  gap: 5px;
  margin-left: auto;
  padding: 0 2px;
  color: var(--t2);
  font-size: var(--fs-xs);
  cursor: pointer;
  transition: color var(--d-btn) var(--e-out);
}

.auto:hover {
  color: var(--t1);
}

.auto-t {
  white-space: nowrap;
}

.vh {
  position: absolute;
  width: 1px;
  height: 1px;
  opacity: 0;
  pointer-events: none;
}

/* ── 日志区 ── */
.logpane {
  min-height: 0;
  flex: 1;
}

/* ── 状态行 ── */
.statusline {
  display: flex;
  height: 20px;
  flex: none;
  align-items: center;
  gap: 5px;
  padding: 0 2px;
}

.st-k {
  color: var(--t3);
  font-size: var(--fs-xs);
}

.st-v {
  color: var(--t2);
  font-size: var(--fs-xs);
  white-space: nowrap;
}

.st-sep {
  width: 1px;
  height: 9px;
  flex: none;
  margin: 0 2px;
  background: var(--edge);
}

.st-fill {
  flex: 1;
}

/* ── 拖动浮层 ── */
.slot-ghost {
  position: fixed;
  z-index: 50;
  display: grid;
  width: 30px;
  height: 30px;
  margin: -15px 0 0 -15px;
  place-items: center;
  overflow: hidden;
  border: 1px solid var(--acc);
  border-radius: var(--r-sm);
  background: var(--s3);
  box-shadow: var(--sh-float);
  color: var(--t1);
  font-size: var(--fs-xs);
  font-weight: 600;
  pointer-events: none;
  opacity: 0.94;
}

.slot-ghost img {
  width: 100%;
  height: 100%;
  object-fit: cover;
}
</style>
