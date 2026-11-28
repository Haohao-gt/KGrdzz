<script setup>
import { ref, reactive, computed, onMounted, onBeforeUnmount, watch, nextTick } from 'vue'
import { game, showToast, api, refresh, stateText } from '../store.js'

const props = defineProps({ active: { type: Boolean, default: true } })

/* ── 功能1：作弊数值面板 ──
   偏移全部落在后端 server.py 的 CHEATS 表（CE 实测），前端只负责取值与按钮态。
   lock:true = 需锁定项：点「改·锁」写入后按钮变成金色「锁定」，再点一次解锁。
   只有坐标需要「读」（位置一直变，要先捡回当前值）；其余项写完即生效，不挂读按钮。 */

const busy = ref(false)
const last = ref('')
const itemChoices = ref([])
const itemKind = ref(8010020)
const itemAmount = ref(50)
const itemLoading = ref(true)
/* 后端按种类给出 ready：只有找到「类型状态添加路径」的种类才允许添加。
   缺字段按可用处理，避免旧宿主下发时整块UI变灰。 */
const pickedItem = computed(() => itemChoices.value.find(i => i.id === itemKind.value) || null)
const itemReady = computed(() => !!pickedItem.value && pickedItem.value.ready !== false)
const itemNote = computed(() => (pickedItem.value && pickedItem.value.note) || '')
// 列表到底给了几项、其中几项能真加进去，直接标在组头，免得把“灰掉一项”看成“列表缺了”。
const itemReadyCount = computed(() => itemChoices.value.filter(i => i.ready !== false).length)
const itemCount = computed(() => itemChoices.value.length)
/* 原本常驻在图下的一段说明，挪进 ? 里：占位少、随时能查 */
const itemTip = computed(() => '对局背包道具共 ' + itemCount.value + ' 种，能真加进去的 '
  + itemReadyCount.value + ' 种；金币、宝石这类背包材料不在对局道具系统里，加不进去。'
  + '数量为「设为」，即覆盖当前数量。')
/* 原生 <select> 的展开列表由 WebView2 用系统字体渲染，字号一定比界面大一号、
   长名还会被系统截断；换成自绘下拉后字号/行高/宽度全由本页 CSS 决定。 */
const itemOpen = ref(false)
function pickItem(item) {
  itemKind.value = item.id
  itemOpen.value = false
}
function closeItemPick(e) {
  if (!e.target?.closest?.('.item-pick')) itemOpen.value = false
}
function closeItemPickByKey(e) {
  if (e.key === 'Escape') itemOpen.value = false
}
onMounted(async () => {
  document.addEventListener('pointerdown', closeItemPick, true)
  document.addEventListener('keydown', closeItemPickByKey)
  try {
    const d = await api('/api/items')
    if (d.ok && Array.isArray(d.items)) itemChoices.value = d.items
  } catch (e) {
    showToast('道具列表读取失败：' + e.message, 'err')
  } finally { itemLoading.value = false }
})
onBeforeUnmount(() => {
  document.removeEventListener('pointerdown', closeItemPick, true)
  document.removeEventListener('keydown', closeItemPickByKey)
})
async function addItem() {
  if (!itemReady.value) return showToast(itemNote.value || '该道具暂不可添加', 'err')
  if (!Number.isInteger(itemAmount.value) || itemAmount.value < 1 || itemAmount.value > 2147483647)
    return showToast('数量须为1至2147483647的整数（覆盖当前数量）', 'err')
  const d = await post('/api/items/add', { kind: itemKind.value, amount: itemAmount.value })
  if (d?.ok) flash('custom_item')
}

/* 写入成功后的短暂高亮：只标刚操作的那一行，600ms 后自动清掉 */
const flashed = ref('')
let flashTimer = null
function flash(k) {
  flashed.value = k
  clearTimeout(flashTimer)
  flashTimer = setTimeout(() => {
    flashed.value = ''
  }, 620)
}

const F = reactive([
  // 数值修改 · 实用
  { k: 'hp',      n: '血量',     v: 10000,   lock: true,  grp: 'a' },
  { k: 'hp_max',  n: '血量上限', v: 99999,   lock: false, grp: 'a' },
  { k: 'pickup',  n: '拾取范围', v: 525,     lock: true,  grp: 'a' },
  { k: 'item',    n: '道具数',   v: 50,      lock: false, grp: 'a' },
  { k: 'speed',   n: '移速',     v: 450,     lock: true,  grp: 'a' },
  { k: 'atk',     n: '普攻距离', v: 4000,    lock: true,  grp: 'a' },
  { k: 'score',   n: '当局分数', v: 8888,    lock: false, grp: 'a' },
  { k: 'level',   n: '等级',     v: 9,       lock: false, grp: 'a' },
  { k: 'skilllv', n: '技能档位', v: 8,       lock: false, grp: 'a' },
  // 数值修改 · 娱乐
  { k: 'size',    n: '人物大小', v: 350,     lock: false, grp: 'b' },
  // 碰撞体积 = Entity+0x14C（Entity::getPhysicalRadius @ GameLogic!0x1000BCE0）。
  // 改小能钻缝、改大会被墙卡住。自然值跟角色走（不是常数），所以留空 = 锁当前实际值，
  // 否则一勾就把人物压成一个点。
  { k: 'collision', n: '碰撞体积', v: null,  lock: true,  grp: 'b', follow: true },
  { k: 'kills',   n: '击杀数',   v: 100,     lock: true,  grp: 'b' },
  // 结算按 K/D/A 算英雄熟练度：死亡数填负数就是加分项（-9999 结算能加近两万）。
  { k: 'deaths',  n: '死亡数',   v: 0,       lock: false, grp: 'b', neg: true },
  { k: 'assists', n: '助攻数',   v: 0,       lock: false, grp: 'b', neg: true },
  { k: 'combo',   n: '连击数',   v: 5201314, lock: true,  grp: 'b' },
])

/* 坐标编辑已移到「玩家控制」页，这里只留 V 键瞬移的位移量 */
const warp = reactive({ k: 'warp', n: 'V键瞬移', v: 1.2 })

const SW = reactive([
  { k: 'stamina_lock', n: '锁定体力', ok: true, on: false },
  { k: 'zombie',       n: '僵尸跳',   ok: true, on: false },
  { k: 'freeze',       n: '凝固空气', ok: true, on: false },
  { k: 'fast',         n: '快刀',     ok: true, on: false },
  { k: 'warp',         n: 'V键瞬移',  ok: true, on: false },
  { k: 'item_interval', n: '道具无间隔', ok: true, on: false },
  { k: 'endless_pick', n: '无限选BUFF', ok: true, on: false },
])

const cheat = computed(() => game.cheat || { values: {}, locks: [], switches: {} })
const isLocked = (f) => (cheat.value.locks || []).includes(f.k)
const groupA = F.filter((f) => f.grp === 'a')
const groupB = F.filter((f) => f.grp === 'b')
const warpOn = computed(() => Boolean(cheat.value.switches && cheat.value.switches.warp))

/* 开关状态以后端为准（F5 之后也能恢复显示） */
watch(() => cheat.value.switches, (v) => {
  if (!v) return
  for (const s of SW) if (typeof v[s.k] === 'boolean') s.on = v[s.k]
}, { deep: true, immediate: true })

/* 坐标回填已移除：坐标编辑在「玩家控制」页按玩家逐个操作 */
function round1(v) { return Math.round(Number(v) * 10) / 10 }

/* V 键热键的位移量同步给后端（宿主的全局钩子读这个值），首次进来回填一次 */
let warpSynced = false
let warpTimer = null
function pushWarpPref() {
  clearTimeout(warpTimer)
  warpTimer = setTimeout(() => {
    api('/api/cheat/warp/pref', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ value: Number(warp.v) || 0 }),
    }).catch(() => {})
  }, 250)
}
watch(() => cheat.value.warpValue, (v) => {
  if (warpSynced) return
  if (typeof v === 'number' && v > 0) {
    warp.v = v
    warpSynced = true
  }
})

const b = computed(() => game.battle || {})
function fmtClock(s) {
  const v = Math.max(0, Math.floor(Number(s) || 0))
  return String(Math.floor(v / 60)).padStart(2, '0') + ':' + String(v % 60).padStart(2, '0')
}

const scroller = ref(null)
const touched = ref(false)
/* WebView2 会在渲染后恢复/锚定滚动位置，这里在几个时间点强制回到顶部；
   用户一旦自己滚过（wheel / 触摸 / 按下）就不再干预 */
function top() {
  if (touched.value) return
  if (scroller.value) scroller.value.scrollTop = 0
}
function onUserScroll() {
  touched.value = true
}
onMounted(() => {
  nextTick(top)
  ;[120, 400, 900, 1600].forEach((t) => setTimeout(top, t))
})
watch(() => props.active, (v) => {
  if (v) {
    touched.value = false
    nextTick(top)
    ;[120, 500].forEach((t) => setTimeout(top, t))
  }
})
const settleBlock = computed(() => {
  if (!game.pid) return '未连接游戏进程'
  if (!b.value.inBattle) return '还在大厅，进入对局后才能结算'
  if ((b.value.end ?? -1) >= 0) return `结算倒计时已在运行（剩 ${b.value.end} 帧）`
  if (b.value.state !== 2) return `当前不在对战中（MatchState=${b.value.state}）`
  if (!b.value.live) return `战斗帧冻结（frame ${b.value.frame}），切回游戏窗口再试`
  return ''
})
const settleReady = computed(() => !settleBlock.value)
const entReady = computed(() => Boolean(cheat.value.ready))

async function post(url, body, blockText) {
  if (busy.value) return
  if (blockText) return showToast(blockText, 'err')
  busy.value = true
  try {
    const d = await api(url, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(body || {}),
    })
    showToast(d.msg, d.ok ? 'ok' : 'err')
    last.value = d.msg
    return d
  } catch (e) {
    showToast('请求失败：' + e.message, 'err')
  } finally {
    busy.value = false
    setTimeout(() => refresh().catch(() => {}), 400)
  }
}

/* 改：锁定项切换锁定态，普通项单次写入 */
async function doChange(f) {
  if (!entReady.value) return showToast('未定位到本地玩家实体（实体链为空）', 'err')
  // follow 项留空 = 不指定值，后端按「读当前值再锁」处理（碰撞体积就是这类）
  const blank = f.follow && (f.v === null || f.v === '' || f.v === undefined)
  const raw = blank ? Number.NaN : Number(f.v)
  // 整数字段填负数：直接说清楚，别让后端悄悄夹成 0
  if (!blank && Number.isFinite(raw) && raw < 0 && !f.float) {
    f.v = 0
    return showToast(`${f.n} 不支持负数，已按 0 处理`, 'err')
  }
  if (!blank && !Number.isFinite(raw)) return showToast(`${f.n} 要填数字`, 'err')
  const payload = blank ? null : Number(f.v)
  const d = f.lock
    ? await post('/api/cheat/lock', { key: f.k, on: !isLocked(f), value: payload })
    : await post('/api/cheat/write', { key: f.k, value: blank ? null : payload })
  if (d && d.ok) flash(f.k)
  return d
}

/* 开关：勾上才启用；V键瞬移的宿主钩子跟着勾选状态走（见下面的 watch） */
async function doSwitch(s) {
  const d = await post('/api/cheat/switch', { key: s.k, on: !s.on })
  if (!d || !d.ok) return
  s.on = !s.on
}

/* 勾选「V键瞬移」→ 宿主挂全局 V 钩子；取消 → 卸掉。页面重载后也会按后端状态恢复。 */
watch(warpOn, (v) => {
  const m = window.chrome && window.chrome.webview
  try { m && m.postMessage(v ? 'hot_on' : 'hot_off') } catch {}
})

function doWarp() {
  if (!warpOn.value) return showToast('先勾选「V键瞬移」再瞬移', 'err')
  if (!entReady.value) return showToast('未定位到本地玩家实体（实体链为空）', 'err')
  post('/api/cheat/hot/warp', {})
}

function doSettle() {
  post('/api/settle', {}, settleBlock.value)
}

/* ── 技能槽位数量 ──
   后端把 SMapInfo::GetMaxSkillNum() 改写成 `mov eax,N; ret`：
   这函数决定「等级分数表」建几档，而档数就是可点卡次数 / 技能槽上限。
   补丁下一局开局生效；如果本局等级表还有容量，后端会顺手把本局也加长。 */
const slots = computed(() => game.slots || {})
const slotWant = ref(12)
const slotCap = computed(() => Number(slots.value.cap) || 0)
const slotCapMax = computed(() => Number(slots.value.capMax) || 0)
const slotPatched = computed(() => Boolean(slots.value.patched))
const slotNote = computed(() => {
  const want = Number(slots.value.want) || 0
  if (!want) return '未设置：本局按地图默认档数走'
  if (slotCap.value === want) return `本局已是 ${want} 档（设置已生效）`
  if (slotCapMax.value && want > slotCapMax.value) {
    return `已设置 ${want} 档；本局已分配 ${slotCapMax.value} 档，超出部分用游戏自身的 push_back 扩容补上`
  }
  return `已设置 ${want} 档，下一局开局生效`
})
const slotTip = computed(() => {
  const parts = [slotCap.value ? `本局 ${slotCap.value} 档` : '不在对局']
  if (slotCapMax.value) parts.push(`等级表已分配容量 ${slotCapMax.value} 档`)
  parts.push(slotNote.value)
  parts.push('档数 = 可点卡次数 = 技能槽上限（SMapInfo::GetMaxSkillNum）')
  parts.push('本局容量只是开局建表时的预留（1.5 倍扩容的产物，常见 13）；超了就用游戏自己的 push_back 现场扩容，不用等下一局')
  return parts.join(' · ')
})

watch(slotPatched, () => {
  const w = Number(slots.value.want) || 0
  if (w) slotWant.value = w
})

async function doSlotApply() {
  const n = Math.round(Number(slotWant.value))
  if (!Number.isFinite(n)) return showToast('槽位数要填数字', 'err')
  if (n < 2 || n > 40) return showToast('槽位数要在 2~40 之间', 'err')
  const d = await post('/api/skill/slots/apply', { slots: n })
  if (d?.ok) flash('slot')
}

function doSlotOff() {
  post('/api/skill/slots/off', {})
}
</script>

<template>
  <div class="tp">
    <!-- ── 战况条：整屏唯一的视觉焦点放在「分数」，22px；其余全部 11px 以下 ── -->
    <div class="sbar">
      <div class="sb-lead">
        <i class="dot" :class="game.pid ? (b.inBattle ? 'on' : 'wait') : 'off'"></i>
        <span class="sb-col">
          <span class="sb-k">对局</span>
          <span class="sb-v">{{
            !game.pid ? '未连接' : b.inBattle ? (b.live ? '对战中' : '已结束') : '等待对局'
          }}</span>
        </span>
      </div>

      <div class="sb-focus">
        <span class="sb-num mono" :class="{ na: !(b.score >= 0) }">{{ b.score >= 0 ? b.score : '—' }}</span>
        <span class="sb-cap">当局分数</span>
      </div>

      <div class="sb-meta">
        <span class="sb-col end">
          <span class="sb-k">倒计时</span>
          <span class="sb-v mono">{{ b.end >= 0 ? b.end : '—' }}</span>
        </span>
        <span class="sb-col end">
          <span class="sb-k">用时</span>
          <span class="sb-v mono">{{ fmtClock(b.clock) }}</span>
        </span>
        <span v-if="cheat.dir !== undefined" class="sb-col end">
          <span class="sb-k">方向</span>
          <span class="sb-v mono">{{ cheat.dir }}°</span>
        </span>
      </div>
    </div>

    <div class="tp-body">
      <!-- ── 左栏：即时动作 + 开关 ── -->
      <div class="col-l">
        <div class="pane">
          <div class="pane-hd">
            <span class="hd-title">小工具</span>
            <span class="hd-fill"></span>
            <span class="tag" :class="entReady ? 'ok' : 'warn'">
              {{ entReady ? '已定位' : '未定位' }}
            </span>
          </div>
          <div class="tool-bd">
            <div class="tool-row">
              <span class="tr-name">秒结算</span>
              <button class="btn btn-primary" type="button" :disabled="busy" @click="doSettle">
                <Icon name="bolt" :size="12" :w="1.7" />
                <span>{{ busy ? '处理中' : '立即结算' }}</span>
              </button>
            </div>
            <p class="tr-desc" :class="{ bad: !settleReady }">
              {{ settleReady ? '点火 BM+0x160 = 0，分数保持真实值' : settleBlock }}
            </p>
          </div>
        </div>

        <div class="pane pane-sw">
          <div class="pane-hd">
            <span class="hd-title">开关功能</span>
            <span class="hd-fill"></span>
            <span class="hd-meta">{{ SW.filter((s) => s.on).length }}/{{ SW.length }}</span>
          </div>
          <div class="sw-list">
            <button
              v-for="s in SW"
              :key="s.k"
              class="swrow"
              :class="{ on: s.on }"
              type="button"
              :disabled="busy"
              @click="doSwitch(s)"
            >
              <span class="check">
                <svg viewBox="0 0 12 12" fill="none" stroke="currentColor" stroke-width="2"
                     stroke-linecap="round" stroke-linejoin="round">
                  <path d="M2.4 6.3 5 8.9 9.8 3.4" />
                </svg>
              </span>
              <span class="swrow-name">{{ s.n }}</span>
              <span class="swrow-state">{{ s.on ? '已启用' : '未启用' }}</span>
            </button>
          </div>
        </div>
      </div>

      <!-- ── 右栏：数值表格，区域自身滚动 ── -->
      <div class="col-r">
        <div class="pane">
          <div class="pane-hd">
            <span class="hd-title">数值修改</span>
            <span class="hd-fill"></span>
            <span class="hd-meta">改后立即生效</span>
          </div>
          <div class="num-scroll" ref="scroller" @wheel.passive="onUserScroll"
               @pointerdown.passive="onUserScroll" @touchstart.passive="onUserScroll">
            <div class="grp">
              <span class="grp-k">自定义添加道具 <i class="qmark" :title="itemTip">?</i></span>
              <span class="grp-line"></span>
              <span class="hint" v-if="itemChoices.length">{{ itemReadyCount }}/{{ itemChoices.length }}</span>
            </div>
            <div class="nitem wide" :class="{ flash: flashed === 'custom_item' }">
              <div class="item-pick" :class="{ open: itemOpen, disabled: busy || itemLoading || !itemChoices.length }">
                <button class="item-pick-btn" type="button" aria-haspopup="listbox"
                        :aria-expanded="itemOpen ? 'true' : 'false'"
                        :disabled="busy || itemLoading || !itemChoices.length"
                        @click="itemOpen = !itemOpen">
                  <span class="ip-name">{{ pickedItem ? pickedItem.name : (itemLoading ? '读取道具列表…' : '没有可用道具') }}</span>
                  <span v-if="pickedItem" class="ip-badge" :class="{ off: pickedItem.ready === false }">{{ pickedItem.ready === false ? '不可用' : '可用' }}</span>
                  <svg class="ip-caret" viewBox="0 0 8 5" fill="none" stroke="currentColor"
                       stroke-width="1.2" stroke-linecap="round"><path d="M1 1l3 3 3-3" /></svg>
                </button>
                <ul v-if="itemOpen" class="item-pick-list" role="listbox" aria-label="道具种类">
                  <li v-for="item in itemChoices" :key="item.id" role="option"
                      class="item-pick-opt"
                      :class="{ sel: item.id === itemKind, off: item.ready === false }"
                      :aria-selected="item.id === itemKind ? 'true' : 'false'"
                      @click="pickItem(item)">
                    <span class="ip-name" :title="item.name">{{ item.name }}</span>
                    <span class="ip-id">{{ item.id }}</span>
                    <span class="ip-badge" :class="{ off: item.ready === false }">{{ item.ready === false ? '不可用' : '可用' }}</span>
                  </li>
                </ul>
              </div>
              <span class="field slim">
                <input v-model.number="itemAmount" class="num" type="number" min="1" max="2147483647"
                       step="1" aria-label="数量" :disabled="busy" />
              </span>
              <button class="btn btn-mini" type="button"
                      :disabled="busy || itemLoading || !itemChoices.length || !itemReady || !entReady || b.state !== 2"
                      @click="addItem">设为</button>
            </div>
            <p v-if="!itemReady && itemNote" class="item-note">{{ itemNote }}</p>

            <div class="grp">
              <span class="grp-k">数值</span>
              <span class="grp-line"></span>
            </div>

            <div class="nrow">
              <div v-for="f in groupA" :key="f.k" class="nitem" :class="{ flash: flashed === f.k }">
                <span class="nm" :title="f.n">
                  <i v-if="isLocked(f)" class="lockdot"></i>
                  {{ f.n }}
                </span>
                <span class="field slim">
                  <input class="num" type="number" v-model.number="f.v" :disabled="busy" />
                </span>
                <button
                  class="btn btn-mini"
                  :class="{ on: isLocked(f) }"
                  type="button"
                  :disabled="busy || !entReady"
                  @click="doChange(f)"
                >
                  {{ isLocked(f) ? '锁定' : f.lock ? '改·锁' : '改' }}
                </button>
              </div>
              <!-- 技能槽位：档数 = 可点卡次数 = 技能槽上限，走 SMapInfo::GetMaxSkillNum 补丁 -->
              <div class="nitem" :class="{ flash: flashed === 'slot' }">
                <span class="nm" :title="slotTip">
                  <i v-if="slotPatched" class="lockdot"></i>
                  技能槽位
                  <button v-if="slotPatched" class="rst" type="button" :disabled="busy"
                          title="还原为地图默认档数" aria-label="还原技能槽位" @click="doSlotOff">↺</button>
                </span>
                <span class="field slim">
                  <input class="num" type="number" min="2" max="40" step="1"
                         v-model.number="slotWant" :disabled="busy" aria-label="技能槽位数量" />
                </span>
                <button
                  class="btn btn-mini"
                  :class="{ on: slotPatched }"
                  type="button"
                  :disabled="busy || !game.pid"
                  :title="slotTip"
                  @click="doSlotApply"
                >改</button>
              </div>
              <div v-for="f in groupB" :key="f.k" class="nitem" :class="{ flash: flashed === f.k }">
                <span class="nm" :title="f.n">
                  <i v-if="isLocked(f)" class="lockdot"></i>
                  {{ f.n }}
                </span>
                <span class="field slim">
                  <input class="num" type="number" v-model.number="f.v" :disabled="busy" />
                </span>
                <button
                  class="btn btn-mini"
                  :class="{ on: isLocked(f) }"
                  type="button"
                  :disabled="busy || !entReady"
                  @click="doChange(f)"
                >
                  {{ isLocked(f) ? '锁定' : f.lock ? '改·锁' : '改' }}
                </button>
              </div>
            </div>

            <div class="grp">
              <span class="grp-k">位移</span>
              <span class="grp-line"></span>
            </div>

            <div class="nitem wide">
              <span class="nm">
                <span class="kbd">V</span>
                瞬移距离
              </span>
              <span class="field slim">
                <input class="num" type="number" step="0.1" v-model.number="warp.v"
                       :disabled="busy" @input="pushWarpPref" />
              </span>
              <span class="hint wide-hint">地图 141 ~ 187</span>
              <button class="btn btn-mini" type="button" :disabled="busy || !warpOn"
                      @click="doWarp">瞬移</button>
            </div>
          </div>
        </div>
      </div>
    </div>

    <!-- ── 最近一次操作回显 ── -->
    <div class="lastbar">
      <span class="sb-k">最近</span>
      <span class="last-v mono">{{ last || '—' }}</span>
    </div>
  </div>
</template>

<style scoped>
/* ── 页面骨架：600×400 内三段式，中间两栏，全部区域内部滚动 ── */
.tp {
  display: flex;
  height: 100%;
  flex-direction: column;
  gap: var(--sp-2);
  padding: var(--sp-2);
}

/* ── 战况条 ── */
.sbar {
  display: flex;
  height: 54px;
  flex: none;
  align-items: center;
  gap: var(--sp-3);
  padding: 0 var(--sp-3);
  border: 1px solid var(--edge-soft);
  border-radius: var(--r);
  background: var(--s1);
}

.sb-lead {
  display: flex;
  min-width: 0;
  align-items: center;
  gap: 6px;
}

.sb-col {
  display: flex;
  flex-direction: column;
  gap: 1px;
  line-height: 1.25;
}

.sb-col.end {
  align-items: flex-end;
}

.sb-k {
  color: var(--t3);
  font-size: var(--fs-xs);
  font-weight: 400;
  letter-spacing: 0.04em;
  white-space: nowrap;
}

.sb-v {
  color: var(--t1);
  font-size: var(--fs-xs);
  font-weight: 500;
  white-space: nowrap;
}

/* 焦点：比周围大 2 倍，形成唯一视觉重心 */
.sb-focus {
  display: flex;
  align-items: baseline;
  gap: 6px;
  padding-left: var(--sp-3);
  border-left: 1px solid var(--edge-soft);
}

.sb-num {
  color: var(--t1);
  font-size: var(--fs-xl);
  font-weight: 600;
  font-variant-numeric: tabular-nums;
  letter-spacing: -0.015em;
  line-height: 1;
}

.sb-cap {
  color: var(--t3);
  font-size: var(--fs-xs);
  white-space: nowrap;
}

/* 没有分数时收成正文级，避免一个大破折号抢走焦点 */
.sb-num.na {
  color: var(--t3);
  font-size: var(--fs-lg);
  font-weight: 500;
}

.sb-meta {
  display: flex;
  gap: var(--sp-3);
  margin-left: auto;
}

/* ── 两栏 ── */
.tp-body {
  display: flex;
  min-height: 0;
  flex: 1;
  gap: var(--sp-2);
}

.col-l {
  display: flex;
  width: 168px;
  flex: none;
  flex-direction: column;
  gap: var(--sp-2);
}

.col-r {
  display: flex;
  min-width: 0;
  flex: 1;
  flex-direction: column;
}

/* ── 小工具 ── */
.tool-bd {
  display: flex;
  flex-direction: column;
  gap: 6px;
  padding: var(--sp-2) var(--sp-3) 10px;
}

.tool-row {
  display: flex;
  align-items: center;
  gap: var(--sp-2);
}

.tr-name {
  flex: 1;
  color: var(--t1);
  font-size: var(--fs-xs);
  font-weight: 600;
}

.tool-row .btn {
  height: 26px;
  padding: 0 10px;
  font-size: var(--fs-xs);
}

.tr-desc {
  margin: 0;
  color: var(--t3);
  font-size: var(--fs-xs);
  line-height: 1.5;
}

.tr-desc.bad {
  color: var(--warn);
}

/* ── 开关列表 ── */
.pane-sw {
  min-height: 0;
  flex: 1;
}

.sw-list {
  display: flex;
  min-height: 0;
  flex: 1;
  flex-direction: column;
  gap: 0;
  overflow-y: auto;
  padding: 2px;
  -webkit-mask-image: linear-gradient(to bottom, #000 calc(100% - 12px), transparent 100%);
  mask-image: linear-gradient(to bottom, #000 calc(100% - 12px), transparent 100%);
}

.swrow {
  display: flex;
  flex: none;
  align-items: center;
  gap: 6px;
  height: 22px;
  padding: 0 6px;
  border: 1px solid transparent;
  border-radius: var(--r-sm);
  color: var(--t2);
  font-size: var(--fs-xs);
  text-align: left;
  transition: background-color var(--d-btn) var(--e-out), border-color var(--d-btn) var(--e-out),
    color var(--d-btn) var(--e-out);
  animation: rise var(--d-page) var(--e-out) both;
}

/* 错峰入场：靠 nth-child 做延迟，不动 JS */
.swrow:nth-child(1) { animation-delay: 0ms; }
.swrow:nth-child(2) { animation-delay: 22ms; }
.swrow:nth-child(3) { animation-delay: 44ms; }
.swrow:nth-child(4) { animation-delay: 66ms; }
.swrow:nth-child(5) { animation-delay: 88ms; }

.swrow:hover:not(:disabled) {
  background: var(--s2);
  color: var(--t1);
}

.swrow.on {
  background: var(--acc-dim);
  border-color: var(--acc-line);
  color: var(--t1);
}

.swrow:active:not(:disabled) {
  background: var(--s3);
  transition-duration: 60ms;
}

.swrow:disabled {
  cursor: not-allowed;
  opacity: 0.5;
}

.swrow-name {
  flex: 1;
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.swrow-state {
  flex: none;
  color: var(--t3);
  font-size: var(--fs-xs);
  transition: color var(--d-sw) var(--e-out);
}

.swrow.on .swrow-state {
  color: var(--acc-hi);
}

/* ── 数值表格 ── */
.num-scroll {
  display: flex;
  min-height: 0;
  flex: 1;
  flex-direction: column;
  gap: 1px;
  overflow-y: auto;
  padding: 4px var(--sp-2) 6px;
}

.grp {
  display: flex;
  align-items: center;
  gap: 6px;
  padding: 2px 2px 1px;
}

.grp-k {
  color: var(--t3);
  font-size: var(--fs-xs);
  font-weight: 500;
  letter-spacing: 0.08em;
}

.grp-line {
  height: 1px;
  flex: 1;
  background: var(--edge-soft);
}

.nrow {
  display: grid;
  grid-template-columns: 1fr 1fr;
  gap: 2px var(--sp-2);
}

.nitem {
  display: flex;
  min-width: 0;
  align-items: center;
  gap: 4px;
  height: 24px;
  padding: 0 2px;
  border-radius: var(--r-xs);
}

.nm {
  display: flex;
  min-width: 0;
  flex: 1;
  align-items: center;
  gap: 4px;
  overflow: hidden;
  color: var(--t2);
  font-size: var(--fs-xs);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.lockdot {
  width: 4px;
  height: 4px;
  flex: none;
  border-radius: 50%;
  background: var(--acc);
}

/* 行内迷你「还原」：不占按钮列宽度，跟在名称后面 */
.rst {
  flex: none;
  width: 12px;
  height: 12px;
  padding: 0;
  border: 0;
  border-radius: 50%;
  background: none;
  color: var(--t3);
  font-size: 10px;
  line-height: 12px;
  cursor: pointer;
}

.rst:hover { color: var(--t1); background: var(--edge-soft); }

.field.slim {
  height: 20px;
  flex: none;
  padding: 0 5px;
}

.nitem .field {
  width: 70px;
}

.nitem .btn-mini {
  width: 40px;
  height: 20px;
  flex: none;
  padding: 0;
}

.nitem .btn-mini:disabled {
  background: #12161a;
}

/* 坐标整行：不参与两列栅格 */
.nitem.wide {
  height: 24px;
  gap: 5px;
  padding: 0 2px;
}

.nitem.wide .nm {
  flex: none;
  width: 70px;
}

/* 自绘下拉：展开层字号与按钮完全一致，都是 12px，不再借用系统字体。
   按钮吃满剩余宽度（数量框固定 70px），长名以省略号收尾、悬停看全名。 */
.nitem.wide .item-pick {
  position: relative;
  flex: 1;
  min-width: 0;
}

.nitem.wide .item-pick-btn {
  display: flex;
  align-items: center;
  gap: 6px;
  width: 100%;
  min-width: 0;
  height: 20px;
  padding: 0 4px 0 6px;
  border: 1px solid var(--edge);
  border-radius: var(--r-xs);
  background: var(--input);
  color: var(--t1);
  font-family: inherit;
  font-size: var(--fs-xs);
  line-height: 18px;
  cursor: pointer;
  transition: border-color var(--d-fast, 140ms) linear;
}

.nitem.wide .item-pick-btn:hover:enabled {
  border-color: var(--edge-strong, var(--edge));
}

.nitem.wide .item-pick.open .item-pick-btn {
  border-color: var(--acc-line);
}

.nitem.wide .item-pick.disabled .item-pick-btn {
  color: var(--t3);
  cursor: default;
}

.nitem.wide .item-pick .ip-name {
  flex: 1;
  min-width: 0;
  overflow: hidden;
  font-size: var(--fs-xs);
  line-height: 18px;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.nitem.wide .item-pick .ip-caret {
  flex: none;
  width: 8px;
  height: 5px;
  color: #939fa9;
}

.nitem.wide .item-pick.open .ip-caret {
  transform: rotate(180deg);
}

.nitem.wide .ip-badge {
  flex: none;
  padding: 0 4px;
  border-radius: 3px;
  background: rgba(96, 196, 132, 0.16);
  color: #6fd08c;
  font-size: 11px;
  line-height: 15px;
  white-space: nowrap;
}

.nitem.wide .ip-badge.off {
  background: rgba(220, 120, 96, 0.16);
  color: #e08a72;
}

.nitem.wide .item-pick-list {
  position: absolute;
  z-index: 40;
  top: calc(100% + 3px);
  left: 0;
  width: 100%;
  margin: 0;
  padding: 3px;
  list-style: none;
  border: 1px solid var(--edge-strong, var(--edge));
  border-radius: var(--r-xs);
  background: #12161a;
  box-shadow: 0 8px 20px rgba(0, 0, 0, 0.45);
}

.nitem.wide .item-pick-opt {
  display: flex;
  align-items: center;
  gap: 6px;
  padding: 3px 5px;
  border-radius: 3px;
  color: var(--t1);
  font-size: var(--fs-xs);
  line-height: 18px;
  white-space: nowrap;
  cursor: pointer;
}

.nitem.wide .item-pick-opt .ip-name {
  flex: 1;
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
}

.nitem.wide .item-pick-opt .ip-id {
  flex: none;
  color: var(--t3);
  font-size: 11px;
  font-variant-numeric: tabular-nums;
}

.nitem.wide .item-pick-opt:hover {
  background: rgba(255, 255, 255, 0.06);
}

.nitem.wide .item-pick-opt.sel {
  background: rgba(120, 168, 255, 0.16);
}

.nitem.wide .item-pick-opt.off .ip-name {
  color: var(--t3);
}

.nitem.wide .field.slim {
  width: 70px;
  flex: none;
}

/* 种类不可用时的说明：只占一行，不挤压上面的栅格 */
.item-note {
  margin: -2px 0 0;
  padding: 0 2px;
  color: var(--t3);
  font-size: var(--fs-xs);
  line-height: 1.5;
}

.axis {
  color: var(--t3);
  font-size: var(--fs-xs);
  font-weight: 600;
}

.hint {
  color: var(--t3);
  font-size: var(--fs-xs);
  font-style: normal;
  font-family: var(--ff-mono);
}

.wide-hint {
  flex: 1;
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  text-align: right;
}

/* 写入成功：格子边框闪一次，不抖布局 */
.nitem.flash .field {
  animation: flashOk 620ms var(--e-out);
}

/* ── 最近回显 ── */
.lastbar {
  display: flex;
  height: 26px;
  flex: none;
  align-items: center;
  gap: 6px;
  padding: 0 var(--sp-3);
  border: 1px solid var(--edge-soft);
  border-radius: var(--r);
  background: var(--s1);
}

.last-v {
  flex: 1;
  min-width: 0;
  overflow: hidden;
  color: var(--t2);
  font-size: var(--fs-xs);
  text-overflow: ellipsis;
  white-space: nowrap;
}
</style>
