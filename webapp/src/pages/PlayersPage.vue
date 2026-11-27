<script setup>
import { ref, reactive, computed, onMounted, onBeforeUnmount, watch } from 'vue'
import { game, showToast, api } from '../store.js'

const props = defineProps({ active: { type: Boolean, default: true } })

/* ── 玩家控制 ──
   数据源：/api/players 读 BattleManager+0x14 的 vector<pair<int key, Entity*>>，
   按模型路径 character/babarian/*.c3b 过滤掉特效/场景/宠物。
   写：一次性批量（血量/上限/分数/坐标）走 apply；持续生效（吸人/秒死）走 mode。
   注意血量与坐标是服务器权威的，单次写完下一帧会被拉回，所以持续项必须挂线程。 */

const players = ref([])
const ops = ref([])
const busy = ref(false)
const last = ref('')
const sel = reactive({})
const bulk = reactive({ hp: '', hpMax: '', score: '', level: '', scoreLv: '', x: '', y: '' })
const pull = reactive({ layout: 'eight', direction: 0, distance: 1.6 })
const directions = ['右', '右上', '上', '左上', '左', '左下', '下', '右下']
function pullTitle(op) {
  return (op.pullLayout === 'direction' ? directions[op.pullDirection] : '八方向') + ' · 距离 ' + op.pullDistance
}

const keys = computed(() => Object.keys(sel).filter((k) => sel[k]).map(Number))
const n = computed(() => keys.value.length)

const opMap = computed(() => {
  const m = {}
  for (const o of ops.value) if (o) m[o.key] = o
  return m
})

/* 排名按分数降序现算：后端只负责把「我」排最前，名次得看真分数 */
const rankOf = computed(() => {
  const m = {}
  const list = players.value.slice().sort((a, b) => (b.score - a.score) || (a.key - b.key))
  list.forEach((p, i) => { m[p.key] = i + 1 })
  return m
})

const alive = computed(() => players.value.filter((p) => p.alive === true).length)
const unknownAlive = computed(() => players.value.filter((p) => p.alive == null).length)

function campCls(c) {
  if (c === 1) return 'c1'
  if (c === 2) return 'c2'
  if (c === 3) return 'c3'
  return 'cx'
}

/* 阵营语义：1/2/3 是三支队伍，0 或其它值=还没分队（大厅、单人训练）。
   文字直接写「队1…」，不猜游戏里叫什么颜色，避免叫错。 */
function campName(c) {
  if (c === 1 || c === 2 || c === 3) return '队' + c
  return '无队'
}

/* 列表按「队 → 分数」排，同队的人挨在一起，一眼能数出谁和谁一伙 */
const sorted = computed(() => players.value.slice().sort((a, b) => {
  const ca = a.camp || 9
  const cb = b.camp || 9
  if (ca !== cb) return ca - cb
  return (b.score - a.score) || (a.key - b.key)
}))

const campCounts = computed(() => {
  const m = new Map()
  for (const p of players.value) {
    const c = (p.camp === 1 || p.camp === 2 || p.camp === 3) ? p.camp : 0
    m.set(c, (m.get(c) || 0) + 1)
  }
  return [...m.entries()].sort((a, b) => (a[0] || 9) - (b[0] || 9))
})
function hpPct(p) {
  const max = Math.max(1, Number(p.hpMax) || 0)
  return Math.max(0, Math.min(100, (Math.max(0, Number(p.hp) || 0) / max) * 100))
}
function fmt(v) {
  const x = Number(v) || 0
  return Math.abs(x) >= 1000 ? (x / 1000).toFixed(1) + 'k' : String(Math.round(x))
}
const allOn = (mode) => {
  const targets = keys.value.filter((k) => mode !== 'pull' || !players.value.some((p) => p.key === k && p.me))
  return targets.length > 0 && targets.every((k) => opMap.value[k] && opMap.value[k][mode])
}

let timer = null
let loadSequence = 0
async function load(quiet) {
  if (busy.value || !props.active) return null
  const sequence = ++loadSequence
  const d = await api('/api/players')
  if (sequence !== loadSequence || busy.value || !props.active) return null
  if (!d.ok) {
    if (!quiet) showToast(d.msg || '读取失败', 'err')
    players.value = []
    ops.value = []
    return d
  }
  players.value = d.players || []
  ops.value = d.ops || []
  // 玩家退出对局后把已不存在的 key 从选择里摘掉，避免对着空气下发
  const live = {}
  for (const p of players.value) live[p.key] = true
  for (const k of Object.keys(sel)) if (!live[k]) delete sel[k]
  if (!quiet) last.value = d.msg || ''
  return d
}

function startPoll() {
  stopPoll()
  timer = setInterval(() => { if (props.active) load(true).catch(() => {}) }, 1500)
}
function stopPoll() {
  ++loadSequence
  clearInterval(timer)
  timer = null
}

onMounted(() => { startPoll(); if (props.active) load(true).catch(() => {}) })
onBeforeUnmount(stopPoll)
watch(() => props.active, (v) => {
  if (v) { startPoll(); load(true).catch(() => {}) }
  else stopPoll()
})

function toggleSel(p) {
  if (sel[p.key]) delete sel[p.key]
  else sel[p.key] = true
}
const allSel = computed(() => players.value.length > 0 && n.value === players.value.length)
function toggleAll() {
  if (allSel.value) { for (const k of Object.keys(sel)) delete sel[k] }
  else for (const p of players.value) sel[p.key] = true
}
function clearSel() { for (const k of Object.keys(sel)) delete sel[k] }

async function send(path, body) {
  if (busy.value) return null
  if (!n.value) { showToast('先在列表里勾选玩家', 'err'); return null }
  ++loadSequence
  busy.value = true
  try {
    const d = await api(path, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
    })
    showToast(d.msg, d.ok ? 'ok' : 'err')
    last.value = d.msg || ''
    if (d.ops) ops.value = d.ops
    return d
  } catch (e) {
    showToast('请求失败：' + e.message, 'err')
    return null
  } finally {
    busy.value = false
  }
}

/* 空字符串 = 不改这一项；只有真填了才下发，避免把 0 当成用户意图 */
function numOr(v) {
  if (v === '' || v === null || v === undefined) return null
  const x = Number(v)
  return Number.isFinite(x) ? x : null
}

async function doBulk() {
  const body = { keys: keys.value }
  const hp = numOr(bulk.hp), hpMax = numOr(bulk.hpMax), score = numOr(bulk.score)
  const level = numOr(bulk.level), scoreLv = numOr(bulk.scoreLv)
  if (hp === null && hpMax === null && score === null && level === null && scoreLv === null) {
    return showToast('血量/上限/分数/等级 至少填一项', 'err')
  }
  if (hp !== null) body.hp = hp
  if (hpMax !== null) body.hpMax = hpMax
  if (score !== null) body.score = score
  if (level !== null) body.level = level
  if (scoreLv !== null) body.scoreLv = scoreLv
  const d = await send('/api/players/apply', body)
  if (d && d.ok) load(true).catch(() => {})
}

async function doPos() {
  const x = numOr(bulk.x), y = numOr(bulk.y)
  if (x === null || y === null) return showToast('X 和 Y 要一起填', 'err')
  const d = await send('/api/players/apply', { keys: keys.value, x, y })
  if (d && d.ok) load(true).catch(() => {})
}

async function toggleMode(mode) {
  const on = !allOn(mode)
  const body = { keys: keys.value, mode, on }
  if (mode === 'pull' && on) Object.assign(body, pullBody())
  if (mode === 'pull' && on && !validPull()) return
  const d = await send('/api/players/mode', body)
  if (d && d.ok) load(true).catch(() => {})
}

function pullBody() {
  return { pullLayout: pull.layout, pullDirection: Number(pull.direction), pullDistance: Number(pull.distance) }
}
function validPull() {
  const d = numOr(pull.distance)
  if (d === null || d < 0 || d > 100) {
    showToast('距离请填写 0–100 的数值', 'err')
    return false
  }
  return true
}
async function applyPull() {
  if (!validPull()) return
  const d = await send('/api/players/mode', { keys: keys.value, mode: 'pull', on: true, ...pullBody() })
  if (d && d.ok) load(true).catch(() => {})
}

async function clearAll() {
  ++loadSequence
  busy.value = true
  try {
    const d = await api('/api/players/clear', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: '{}',
    })
    showToast(d.msg, d.ok ? 'ok' : 'err')
    last.value = d.msg || ''
    ops.value = d.ops || []
  } catch (e) {
    showToast('请求失败：' + e.message, 'err')
  } finally {
    busy.value = false
  }
}

const inBattle = computed(() => Boolean(game.battle && game.battle.inBattle))

/* 对局类型：后端按「敌方英雄的 Hero::getAIType()」统计，
   0 = 真人在操控，非 0 = AI 接管；再叠单一/练习模式做兜底。 */
const kind = computed(() => (game.battle && game.battle.kind) || 'unknown')
const modeName = computed(() => (game.battle && game.battle.modeName) || '')
/* MatchType → 模式名 目前只是「字典推断」：0x50 这个值的语义还没在局内对齐过
   （见拆包分析报告 §7-1）。所以先做一致性校验：实测人数 == 表里的总人数才认，
   不认就退回旧的人机/真人结论，名字只放在 tooltip 里当参考，避免显示错的模式名。 */
const modeAligned = computed(() => {
  const bt = game.battle || {}
  if (!bt.modeName || !bt.modeTotal) return false
  const observed = (bt.bots || 0) + (bt.humans || 0) + 1 // 含自己
  return observed === bt.modeTotal
})
const kindText = computed(() => {
  const bt = game.battle || {}
  if (!bt.inBattle) {
    return modeAligned.value ? bt.modeName + ' · 已结束' : '未在对局'
  }
  const n = (bt.bots || 0) + (bt.humans || 0)
  if (modeAligned.value) {
    const layout = bt.modeLayout ? ' · ' + bt.modeLayout : n ? ' · ' + n + '人' : ''
    const kindNote = bt.kind === 'bot' ? ' · AI' : bt.kind === 'human' ? ' · 真人' : ''
    return bt.modeName + layout + kindNote
  }
  const t = bt.kindText || '未知'
  return n ? `${t} · ${n}` : t
})
const kindCls = computed(() => ({
  bot: kind.value === 'bot',
  human: kind.value === 'human',
  mixed: kind.value === 'mixed',
  idle: !inBattle.value,
}))
const kindTip = computed(() => {
  const bt = game.battle || {}
  const bits = []
  bits.push('MatchType=' + (bt.matchType ?? -1)
    + (bt.modeName ? ' → 字典：' + bt.modeName : '（字典未收录）'))
  if (bt.modeName) {
    bits.push('规则：总 ' + (bt.modeTotal || 0) + ' 人 / 每队 ' + (bt.modePerTeam || 0)
      + ' 人 / ' + (bt.modeCamps || 0) + ' 队 / ' + (bt.modeHasAI ? '允许 AI 填充' : '不填 AI'))
    if (bt.modeFile) bits.push('配置：levelconfigexport/' + bt.modeFile)
    bits.push(modeAligned.value ? '✔ 实测人数与字典一致' : '⚠ 实测人数与字典不一致，模式名未采信（0x50 语义待校准）')
  }
  bits.push('实测：AI 英雄 ' + (bt.bots || 0) + ' 名 / 真人英雄 ' + (bt.humans || 0) + ' 名（除自己）')
  if (bt.singleMode) bits.push('单一模式')
  if (bt.exerciseMode) bits.push('练习模式')
  bits.push('判据：Hero::getAIType() = Entity+0x3D0')
  return bits.join('；')
})
</script>

<template>
  <div class="pp">
    <!-- ── 工具条：计数 + 选择操作 ── -->
    <div class="pbar">
      <i class="dot" :class="inBattle ? 'on' : 'wait'"></i>
      <span class="pb-n mono">{{ players.length }}</span>
      <span class="pb-k">名玩家</span>
      <span class="pb-sep"></span>
      <span class="pb-k">存活 <b class="mono">{{ alive }}</b><template v-if="unknownAlive"> · 未知 {{ unknownAlive }}</template></span>
      <span class="pb-sep"></span>
      <span class="mk" :class="kindCls" :title="kindTip">{{ kindText }}</span>
      <span class="pb-sep"></span>
      <span v-for="[c, cnt] in campCounts" :key="'lg' + c" class="cambleg">
        <i class="camp" :class="campCls(c)"></i>{{ campName(c) }} <b class="mono">{{ cnt }}</b>
      </span>
      <span class="pb-fill"></span>
      <button class="btn btn-mini" type="button" :disabled="!players.length" @click="toggleAll">
        {{ allSel ? '全不选' : '全选' }}
      </button>
      <button class="btn btn-mini" type="button" :disabled="!n" @click="clearSel">清空</button>
      <button class="btn btn-mini" type="button" @click="load()">刷新</button>
    </div>

    <!-- ── 玩家列表 ── -->
    <div class="pane pane-list">
      <div class="thead">
        <span class="th-c"></span>
        <span class="th-rank">#</span>
        <span class="th-team">队伍</span>
        <span class="th-name">玩家 / 角色</span>
        <span class="th-hp">血量</span>
        <span class="th-score">分数</span>
        <span class="th-st">状态</span>
      </div>
      <div class="plist">
        <div
          v-for="p in sorted"
          :key="p.key"
          class="prow"
          :data-camp="(p.camp === 1 || p.camp === 2 || p.camp === 3) ? p.camp : 0"
          :class="{ on: sel[p.key], dead: p.alive === false, me: p.me }"
          @click="toggleSel(p)"
        >
          <span class="ck" :class="{ on: sel[p.key] }">
            <svg viewBox="0 0 12 12" fill="none" stroke="currentColor" stroke-width="2"
                 stroke-linecap="round" stroke-linejoin="round">
              <path d="M2.4 6.3 5 8.9 9.8 3.4" />
            </svg>
          </span>
          <span class="prank mono">{{ rankOf[p.key] }}</span>
          <span class="pteam" :class="campCls(p.camp)">
            <i class="camp" :class="campCls(p.camp)"></i>
            <b>{{ campName(p.camp) }}</b>
          </span>
          <span class="pname" :title="(p.character || '未知角色') + (p.skin ? ' · ' + p.skin : '') + ' · ' + (p.model || '')">
            <span class="pn-txt" :title="p.nickname">{{ p.nickname || '玩家 #' + p.key }}</span>
            <i v-if="p.me" class="metag">我</i>
            <i v-else-if="p.bot" class="bottag" :title="'AI 接管（Hero::getAIType = ' + (p.aiType || 0) + '）'">人机</i>
            <i class="lvtag">Lv{{ p.level }}</i>
          </span>
          <span class="php">
            <span class="bar"><i :style="{ width: hpPct(p) + '%' }"></i></span>
            <b class="mono">{{ p.hp }}/{{ p.hpMax }}</b>
          </span>
          <span class="pscore mono">{{ fmt(p.score) }}</span>
          <span class="pst">
            <i v-if="p.alive === false" class="tag t-dead">已亡</i>
            <i v-else-if="p.alive == null" class="tag">未知</i>
            <i v-if="opMap[p.key] && opMap[p.key].pull" class="tag t-pull" :title="pullTitle(opMap[p.key])">吸人</i>
            <i v-if="opMap[p.key] && opMap[p.key].kill" class="tag t-kill"
                :title="opMap[p.key].killError || '死亡保持策略已挂载；已亡标签表示实际观测状态'">{{ opMap[p.key].killError ? '异常' : '保持' }}</i>
            <i v-if="opMap[p.key] && opMap[p.key].revive" class="tag t-revive"
                :title="opMap[p.key].reviveError || '死亡立即复活已挂载：清死亡标志并回满血'">{{ opMap[p.key].reviveError ? '异常' : '速活' }}</i>
          </span>
        </div>

        <div v-if="!players.length" class="pempty">
          <span>{{ inBattle ? '本局还没有可识别的玩家实体' : '还没进入对局' }}</span>
          <span class="pe-hint">进局后列表会自动出现，切回游戏窗口可加速刷新</span>
        </div>
      </div>
    </div>

    <!-- ── 批量操作 ── -->
    <div class="pane pane-ops">
      <div class="ogrid">
        <label class="ocell">
          <span class="olab">血量</span>
          <input class="num" type="number" v-model="bulk.hp" :disabled="busy" />
        </label>
        <label class="ocell">
          <span class="olab">血量上限</span>
          <input class="num" type="number" v-model="bulk.hpMax" :disabled="busy" />
        </label>
        <label class="ocell">
          <span class="olab">分数</span>
          <input class="num" type="number" v-model="bulk.score" :disabled="busy" />
        </label>
        <label class="ocell">
          <span class="olab">等级</span>
          <input class="num" type="number" min="1" max="10" v-model="bulk.level" :disabled="busy" />
        </label>
        <label class="ocell" title="技能档位 = 面板等级 − 1。它决定这一局能翻到第几档卡：0 只能出第一档，8 是全开（满级）。">
          <span class="olab">技能档位 <i class="ohelp">?</i></span>
          <input class="num" type="number" min="0" max="8" v-model="bulk.scoreLv" :disabled="busy" />
        </label>
        <div class="ocell oc-btn">
          <i class="qmark" title="只写填了数字的项，留空 = 不改；整数字段填负数会按 0 写入（等级按 1）">?</i>
          <button class="btn btn-mini on" type="button" :disabled="busy || !n" @click="doBulk">写入数值</button>
        </div>
      </div>

      <div class="orow">
        <label class="ocell ocell-inline"><span class="olab">X</span>
          <input class="num" type="number" step="0.1" v-model="bulk.x" :disabled="busy" /></label>
        <label class="ocell ocell-inline"><span class="olab">Y</span>
          <input class="num" type="number" step="0.1" v-model="bulk.y" :disabled="busy" /></label>
        <button class="btn btn-mini on" type="button" :disabled="busy || !n" @click="doPos">定位</button>
        <span class="ofill"></span>
        <button class="btn btn-mini" :class="{ on: allOn('pull') }" type="button"
                :disabled="busy || !n" @click="toggleMode('pull')">吸人</button>
        <button class="btn btn-mini danger" :class="{ on: allOn('kill') }" type="button"
                :disabled="busy || !n" @click="toggleMode('kill')" title="触发死亡并持续延后复活阶段；停写后恢复游戏计时">死亡保持</button>
        <button class="btn btn-mini" :class="{ on: allOn('revive') }" type="button"
                :disabled="busy || !n" @click="toggleMode('revive')" title="死亡后立刻清死亡标志并回满血，不等游戏倒计时">立即复活</button>
        <button class="btn btn-mini" type="button" :disabled="busy || !ops.length" @click="clearAll">停写</button>
      </div>
      <div class="orow pull-options">
        <label class="olab" for="pull-layout">吸人</label>
        <select id="pull-layout" v-model="pull.layout" :disabled="busy" aria-label="吸人布局">
          <option value="eight">八方向分布</option>
          <option value="direction">指定方向</option>
        </select>
        <select v-if="pull.layout === 'direction'" v-model.number="pull.direction" :disabled="busy" aria-label="吸人方向">
          <option v-for="(label, index) in directions" :key="index" :value="index">{{ label }}</option>
        </select>
        <label class="olab" for="pull-distance">距离</label>
        <span class="field slim"><input id="pull-distance" class="num" type="number" min="0" max="100" step="0.1" v-model="pull.distance" :disabled="busy" /></span>
        <span class="ofill"></span>
        <button class="btn btn-mini" type="button" :disabled="busy || !n" @click="applyPull">应用吸人</button>
      </div>
    </div>

    <!-- ── 最近一次操作回显 ── -->
    <div class="lastbar">
      <span class="lb-k">最近</span>
      <span class="lb-v mono">{{ last || '—' }}</span>
    </div>
  </div>
</template>

<style scoped>
/* ── 骨架：四段纵排，中间列表吃剩余高度并内部滚动 ── */
.pp {
  /* 沿用全局字号，仅提高本页文字与深色表面的对比度。 */
  --t1: #f0f3f6;
  --t2: #d0d8e0;
  --t3: #b1bdc8;
  display: flex;
  height: 100%;
  flex-direction: column;
  gap: 6px;
  padding: var(--sp-2);
}

/* ── 工具条 ── */
.pbar {
  display: flex;
  height: 30px;
  flex: none;
  align-items: center;
  gap: var(--sp-2);
  padding: 0 var(--sp-3);
  border: 1px solid var(--edge-soft);
  border-radius: var(--r);
  background: var(--s1);
}

.pb-n {
  font-size: var(--fs-md);
  font-weight: 600;
  line-height: 1;
  color: var(--t1);
}

.pb-k {
  font-size: var(--fs-xs);
  line-height: 1;
  color: var(--t3);
}

.pb-k b {
  font-weight: 600;
  color: var(--t2);
}

.pb-sep {
  width: 1px;
  height: 12px;
  background: var(--edge);
}

.pb-fill {
  flex: 1;
}

/* ── 列表 ── */
.pane-list {
  display: flex;
  min-height: 0;
  flex: 1;
  flex-direction: column;
  overflow: hidden;
}

.thead {
  display: grid;
  height: 22px;
  flex: none;
  align-items: center;
  padding: 0 var(--sp-2);
  border-bottom: 1px solid var(--edge-soft);
  color: var(--t3);
  font-size: var(--fs-xs);
  gap: var(--sp-2);
  grid-template-columns: 14px 16px 40px minmax(0, 1fr) 90px 48px 76px;
}

.th-team {
  text-align: left;
}

.th-c,
.th-rank {
  text-align: center;
}

.th-score {
  text-align: right;
}

.th-st {
  text-align: right;
}

.plist {
  min-height: 0;
  flex: 1;
  overflow-x: hidden;
  overflow-y: auto;
  padding: 2px;
}

.prow {
  display: grid;
  min-height: 34px;
  cursor: pointer;
  align-items: center;
  border-radius: var(--r-sm);
  padding: 0 var(--sp-2);
  color: var(--t2);
  gap: var(--sp-2);
  grid-template-columns: 14px 16px 40px minmax(0, 1fr) 90px 48px 76px;
  transition: background var(--d-btn) var(--e-out), color var(--d-btn) var(--e-out);
  /* 队色挂在行左侧，扫一眼就知道这一行属于哪队 */
  box-shadow: inset 2px 0 0 transparent;
}

.prow[data-camp="1"] { box-shadow: inset 2px 0 0 var(--acc); }
.prow[data-camp="2"] { box-shadow: inset 2px 0 0 var(--ok); }
.prow[data-camp="3"] { box-shadow: inset 2px 0 0 var(--warn); }
.prow[data-camp="0"] { box-shadow: inset 2px 0 0 var(--s3); }

/* 选中行：底色淡一点，左边保留队色，两者叠加也不会糊 */
.prow.on[data-camp="1"] { background: var(--acc-dim); }
.prow.on[data-camp="2"] { background: var(--ok-dim); }
.prow.on[data-camp="3"] { background: var(--warn-dim); }

/* 队伍列：色点 + 文字，颜色跟队一致 */
.pteam {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  color: var(--t3);
  font-size: var(--fs-xs);
  letter-spacing: 0.02em;
}

.pteam b {
  font-weight: 600;
}

.pteam.c1 { color: var(--acc); }
.pteam.c2 { color: var(--ok); }
.pteam.c3 { color: var(--warn); }

.cambleg {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  color: var(--t3);
  font-size: var(--fs-xs);
  white-space: nowrap;
}

.cambleg .camp {
  width: 6px;
  height: 6px;
}

.prow:hover {
  background: var(--s2);
}

.prow.on {
  background: var(--acc-dim);
  color: var(--t1);
}

.prow.dead .pn-txt,
.prow.dead .pscore {
  color: var(--t3);
}

/* 勾选框：和功能1的开关行同一套视觉 */
.ck {
  display: grid;
  width: 12px;
  height: 12px;
  place-items: center;
  border: 1px solid var(--s4);
  border-radius: var(--r-xs);
  background: var(--input);
  color: transparent;
  transition: background var(--d-sw) var(--e-out), border-color var(--d-sw) var(--e-out);
}

.ck svg {
  width: 9px;
  height: 9px;
}

.ck.on {
  border-color: var(--acc-line);
  background: var(--acc);
  color: var(--acc-ink);
}

.prank {
  color: var(--t3);
  font-size: var(--fs-xs);
  text-align: center;
}

.pname {
  display: flex;
  min-width: 0;
  align-items: center;
  gap: 5px;
}

/* 阵营点：1/2/3 三支队伍，中立灰 */
.camp {
  width: 5px;
  height: 5px;
  flex: none;
  border-radius: 50%;
  background: var(--t3);
}

.camp.c1 { background: var(--acc); }
.camp.c2 { background: var(--ok); }
.camp.c3 { background: var(--warn); }
.camp.cx { background: var(--s4); }

.pn-copy {
  display: flex;
  flex: 1;
  min-width: 0;
  flex-direction: column;
  gap: 2px;
}

.pn-character {
  overflow: hidden;
  color: var(--t2);
  font-size: var(--fs-xs);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.pn-txt {
  display: block;
  overflow: hidden;
  color: var(--t1);
  font-size: var(--fs-xs);
  font-weight: 500;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.metag,
.lvtag {
  flex: none;
  border-radius: var(--r-xs);
  padding: 0 3px;
  font-size: var(--fs-xs);
  font-style: normal;
  line-height: 16px;
}

.metag {
  background: var(--acc-line);
  color: var(--acc-hi);
}

.lvtag {
  background: var(--s3);
  color: var(--t3);
}

/* 人机标记：只标记 AI 接管的敌方英雄，自己那行永远显示「我」 */
.bottag {
  flex: none;
  padding: 0 3px;
  border-radius: var(--r-xs);
  background: rgba(226, 168, 74, 0.16);
  color: #e2a84a;
  font-size: var(--fs-xs);
  font-style: normal;
  line-height: 16px;
}

/* 工具条上的对局类型徽标 */
.mk {
  flex: none;
  max-width: 240px;
  overflow: hidden;
  text-overflow: ellipsis;
  padding: 0 6px;
  border: 1px solid var(--edge-soft);
  border-radius: var(--r-pill);
  font-size: var(--fs-xs);
  line-height: 18px;
  white-space: nowrap;
}

.mk.bot {
  border-color: rgba(226, 168, 74, 0.45);
  background: rgba(226, 168, 74, 0.14);
  color: #e2a84a;
}

.mk.human {
  border-color: rgba(96, 186, 255, 0.45);
  background: rgba(96, 186, 255, 0.14);
  color: #60baff;
}

.mk.mixed {
  border-color: rgba(168, 140, 255, 0.45);
  background: rgba(168, 140, 255, 0.14);
  color: #a88cff;
}

.mk.idle {
  color: var(--t3);
}

.php {
  display: flex;
  min-width: 0;
  flex-direction: column;
  align-items: stretch;
  gap: 4px;
}

.bar {
  position: relative;
  height: 4px;
  flex: none;
  overflow: hidden;
  border-radius: var(--r-pill);
  background: var(--s4);
}

.bar > i {
  display: block;
  height: 100%;
  border-radius: var(--r-pill);
  background: var(--ok);
  transition: width 240ms var(--e-out);
}

.prow.dead .bar > i {
  background: var(--danger);
}

.php b {
  flex: none;
  color: var(--t1);
  font-size: var(--fs-xs);
  font-weight: 500;
}

.pscore {
  color: var(--t2);
  font-size: var(--fs-xs);
  text-align: right;
}

.pst {
  display: flex;
  min-width: 0;
  flex-wrap: wrap;
  justify-content: flex-end;
  align-content: center;
  gap: 3px;
  padding: 3px 0;
}

.tag {
  border-radius: var(--r-xs);
  padding: 0 3px;
  font-size: var(--fs-xs);
  font-style: normal;
  line-height: 16px;
}

.t-dead { background: var(--danger-dim); color: var(--danger); }
.t-pull { background: var(--acc-dim); color: var(--acc-hi); }
.t-kill { background: var(--warn-dim); color: var(--warn); }
.t-revive { background: var(--acc-dim); color: var(--acc-hi); }

.pempty {
  display: flex;
  height: 100%;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  color: var(--t3);
  font-size: var(--fs-xs);
  gap: 3px;
}

.pe-hint {
  color: var(--t3);
  font-size: var(--fs-xs);
}

/* ── 批量操作 ── */
.pane-ops {
  flex: none;
  padding: var(--sp-2);
  gap: var(--sp-2);
  display: flex;
  flex-direction: column;
}

.orow {
  display: flex;
  align-items: center;
  gap: var(--sp-2);
}

.olab {
  flex: none;
  color: var(--t3);
  font-size: var(--fs-xs);
}

.ofill {
  flex: 1;
}

.field.slim {
  width: 52px;
  flex: none;
}

.orow .field.slim .num {
  width: 100%;
  font-size: var(--fs-xs);
  text-align: right;
}

.num::placeholder {
  color: var(--t2);
  font-size: var(--fs-xs);
}

.btn-mini {
  height: 26px;
  flex: none;
  padding: 0 8px;
  font-size: var(--fs-xs);
}

.btn-mini.danger:hover:not(:disabled) {
  border-color: var(--danger);
  color: var(--danger);
}

.btn-mini.danger.on {
  border-color: var(--danger);
  background: var(--danger-dim);
  color: var(--danger);
}

.pull-options select {
  height: 26px;
  min-width: 64px;
  padding: 0 6px;
  border: 1px solid var(--edge-strong);
  border-radius: var(--r-xs);
  background: var(--input);
  color: var(--t1);
  font-size: var(--fs-xs);
}
.pull-options { gap: 6px; }
.orow .field.slim { height: 26px; }

/* ── 最近一次操作 ── */
.lastbar {
  display: flex;
  height: 24px;
  flex: none;
  align-items: center;
  gap: var(--sp-2);
  padding: 0 var(--sp-3);
  border: 1px solid var(--edge-soft);
  border-radius: var(--r);
  background: var(--s1);
}

.lb-k {
  color: var(--t3);
  font-size: var(--fs-xs);
}

.lb-v {
  overflow: hidden;
  color: var(--t2);
  font-size: var(--fs-xs);
  text-overflow: ellipsis;
  white-space: nowrap;
}

/* ── 批量操作区：分组标题 + 自适应网格 ──
   原来是一条 orow 里塞 5 组 label/input + 按钮，800px 宽下必然挤成一团。
   现在按「数值 / 位置 / 动作」三段分开，数值段用等宽网格，每个格子标签在上、输入在下。 */
.pane-ops {
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.ops-hd {
  display: flex;
  align-items: center;
  gap: 8px;
  font-size: var(--fs-xs);
  color: var(--t3);
}

.ops-hd .grp-k {
  color: var(--t2);
  font-weight: 600;
}

.ogrid {
  display: grid;
  grid-template-columns: repeat(5, minmax(0, 1fr)) auto;
  gap: 8px;
  align-items: end;
}

.ocell {
  display: flex;
  flex-direction: column;
  gap: 4px;
  min-width: 0;
}

.ocell .olab {
  font-size: var(--fs-xs);
  color: var(--t3);
  letter-spacing: 0.02em;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}

.ocell .num {
  width: 100%;
  min-width: 0;
  height: 26px;
  padding: 0 6px;
  border: 1px solid var(--edge-strong);
  border-radius: var(--r-sm);
  background: #0c1013;
  color: var(--t1);
  transition: border-color var(--d-input) var(--e-out),
    box-shadow var(--d-input) var(--e-out), background var(--d-input) var(--e-out);
}

.ocell .num:hover {
  border-color: var(--edge-strong);
}

.ocell .num:focus {
  border-color: var(--acc-line);
  box-shadow: 0 0 0 3px var(--acc-dim);
  outline: none;
}

.ocell .num:disabled {
  opacity: 0.5;
}

.oc-btn {
  flex-direction: row;
  align-items: center;
  justify-content: flex-end;
  gap: 6px;
}

.ocell-inline {
  flex-direction: row;
  align-items: center;
  gap: 6px;
}

.ocell-inline .num {
  width: 74px;
}

.ohelp {
  font-style: normal;
  color: var(--acc-hi);
  cursor: help;
  font-weight: 600;
}
</style>