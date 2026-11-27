import { reactive, ref } from 'vue'

/* ── 共享状态：所有页面读同一份，避免各页各轮询一套 ── */
export const game = reactive({
  connected: false,
  pid: 0,
  hero: '',
  level: 0,
  cards: [],
  logs: [],
  mapReady: false,
  mapProgress: 0,
  armed: 0,
  cheat: {
    ready: false,
    values: {},
    locks: [],
    switches: {},
    known: {},
  },
  battle: {
    inBattle: false,
    live: false,
    state: -1,
    frame: 0,
    clock: 0,
    score: -1,
    end: -1,
    leader: -1,
    hero: 0,
    scoreAddr: '',
    matchType: -1,
    singleMode: false,
    exerciseMode: false,
    bots: 0,
    humans: 0,
    kind: 'unknown',
    kindText: '未知',
    slotCap: 0,
  },
  slots: {
    cap: 0,
    capMax: 0,
    want: 0,
    patched: false,
    inMem: 0,
    min: 2,
    max: 40,
  },
})

export const skills = ref([])

export const toast = reactive({ show: false, msg: '', kind: '' })
let toastTimer = null
let toastMs = 0

/* 提示气泡停留时长：普通 6s，错误 8s，长文案再按字数加（每秒约 12 字）。
   鼠标悬停时暂停计时，移开重新计时，点击立即关掉。 */
const TOAST_BASE = 6000
const TOAST_ERR = 8000

function toastArm(ms) {
  toastMs = ms
  clearTimeout(toastTimer)
  toastTimer = setTimeout(() => {
    toast.show = false
  }, ms)
}

export function showToast(msg, kind = '', ms = 0) {
  Object.assign(toast, { show: true, msg, kind })
  const text = String(msg || '')
  const auto = kind === 'err' ? TOAST_ERR : TOAST_BASE
  toastArm(ms > 0 ? ms : Math.max(auto, Math.round((text.length / 12) * 1000) + 2000))
}

/* 悬停暂停 / 移开续期 / 点击关闭 */
export function toastHold() {
  clearTimeout(toastTimer)
}
export function toastRelease() {
  if (toast.show) toastArm(toastMs || TOAST_BASE)
}
export function toastDismiss() {
  clearTimeout(toastTimer)
  toast.show = false
}

/* 每次状态更新 +1，页面用 watch(tick) 挂「刷新后」逻辑 */
export const tick = ref(0)

/* ══ 宿主通道 ═══════════════════════════════════════════════
   以前：fetch('/api/...') → 127.0.0.1:8777 → Python → ctypes
   现在：postMessage → 宿主进程内的 C# 内存层，一次函数调用。
   另外对局状态改由宿主每 200ms 主动推过来，页面不再自己轮询。 */

const host = () => (window.chrome && window.chrome.webview) || null

export function post(cmd) {
  try {
    const m = host()
    if (m) m.postMessage(cmd)
  } catch (e) {
    /* 非 WebView2 环境（浏览器里调样式）忽略 */
  }
}

const pending = new Map()
let seq = 0
let bound = false

/* 绑定宿主的推送与回包。App.vue 挂载时调一次即可。 */
export function bindHost() {
  const m = host()
  if (!m || bound) return
  bound = true
  m.addEventListener('message', (ev) => {
    const d = ev.data
    if (!d || typeof d !== 'object') return
    if (d.push === 'state' && d.data) {
      Object.assign(game, d.data)
      tick.value += 1
      return
    }
    const cb = pending.get(d.id)
    if (cb) {
      pending.delete(d.id)
      cb(d.data)
    }
  })
}

export function api(path, opts) {
  const raw = (opts && opts.body) || '{}'
  return new Promise((resolve) => {
    const m = host()
    if (!m) {
      resolve({ ok: false, msg: '宿主未就绪' })
      return
    }
    let body
    try {
      body = typeof raw === 'string' ? JSON.parse(raw) : raw
    } catch (e) {
      body = {}
    }
    const id = ++seq
    const timer = setTimeout(() => {
      if (pending.has(id)) {
        pending.delete(id)
        resolve({ ok: false, msg: '宿主无响应' })
      }
    }, 8000)
    pending.set(id, (data) => {
      clearTimeout(timer)
      resolve(data || {})
    })
    try {
      m.postMessage({ id, path, body })
    } catch (e) {
      clearTimeout(timer)
      pending.delete(id)
      resolve({ ok: false, msg: '发送失败：' + e.message })
    }
  })
}

export async function loadSkills() {
  const d = await api('/api/skills')
  skills.value = d.skills || []
}

export async function refresh() {
  const st = await api('/api/state')
  Object.assign(game, st)
  tick.value += 1
  return st
}

export async function connect(silent = false) {
  const d = await api('/api/connect')
  if (!silent) showToast(d.msg, d.ok ? 'ok' : 'err')
  await refresh()
  return d.ok
}

export const STATE_TEXT = ['准备', '开局倒计时', '对战中', '结算']

export function stateText(s) {
  return STATE_TEXT[s] || '未知'
}
