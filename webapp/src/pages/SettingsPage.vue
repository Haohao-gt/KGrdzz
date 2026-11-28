<script setup>
import { ref, computed, onMounted, onBeforeUnmount, watch, nextTick } from 'vue'
import rewardUrl from '../assets/reward.jpg'
import { version } from '../../package.json'
import { post, showToast } from '../store'

/* ── 联系方式 ──
   QQ 与群号点一下复制：走宿主的 clip: 命令直接写系统剪贴板，
   比 navigator.clipboard 稳（WebView2 虚拟主机下权限提示会挡一次）。
   加群链接交给宿主的 open: 命令用默认浏览器打开，宿主侧只放行 qm.qq.com / jq.qq.com。 */
const AUTHOR_QQ = '2937875788'
const GROUP_NO = '982584509'
const GROUP_URL = 'https://qm.qq.com/q/owlH2aQEUg'

function copy(text, label) {
  post('clip:' + text)
  showToast('已复制' + label + '：' + text, 'ok')
}

function openGroup() {
  post('open:' + GROUP_URL)
}

const scaleKey = 'wilds.ui.scale'
function readScale() {
  try {
    const n = Number(localStorage.getItem(scaleKey) || 100)
    return Number.isFinite(n) ? Math.max(75, Math.min(150, Math.round(n / 5) * 5)) : 100
  } catch { return 100 }
}
const uiScale = ref(readScale())
function applyScale() {
  post('zoom:' + uiScale.value / 100)
  try { localStorage.setItem(scaleKey, String(uiScale.value)) } catch { }
}
function resetScale() { uiScale.value = 100; applyScale() }
onMounted(applyScale)

const props = defineProps({ active: { type: Boolean, default: true } })

/* 设置页：作者署名 + 赞赏码；说明内容按「快捷键 / 功能参数」分组展示，条目与数值以参考图为准 */
const zoom = ref(false)
/* 轨道已填充比例：75%–150% 映射到 0–100% */
const scalePct = computed(() => Math.round(((uiScale.value - 75) / 75) * 1000) / 10)
const scroller = ref(null)

function top() {
  if (scroller.value) scroller.value.scrollTop = 0
}
onMounted(() => {
  nextTick(top)
  setTimeout(top, 400)
})
watch(() => props.active, (v) => {
  if (v) nextTick(top)
})

/* 说明只写当前版本真实存在、且行为已核到代码的条目；没有的东西不占位。
   g: key = 快捷键类，param = 功能参数类 */
const NOTES = [
  { g: 'key', k: 'V键瞬移', v: '勾选后才注册热键，不勾选按 V 无反应；左侧数值是瞬移距离（地图坐标格，支持小数），游戏在前台时按 V 朝当前朝向冲这段距离' },

  { g: 'param', k: '血量', v: '锁定项：写入后每 50ms 回写一次，服务器拉回来也压回去' },
  { g: 'param', k: '血量上限', v: '只写一次，不锁定；上限调低后当前血量会在下次受伤时被夹到新上限' },
  { g: 'param', k: '移速', v: '150 为初始移速；锁定项' },
  { g: 'param', k: '普攻距离', v: '76 为初始距离，4000 基本等于全图；锁定项，真人局易被服务端判定' },
  { g: 'param', k: '拾取范围', v: '105 为初始范围；锁定项' },
  { g: 'param', k: '人物大小', v: '195 为初始大小' },
  { g: 'param', k: '道具数', v: '改手中已有道具的数量，一次写入，不持续锁定' },
  { g: 'param', k: '自定义添加道具', v: '选种类 + 数量后点添加，走游戏原生的道具调度（加类型状态 → 绑定 → 数量）；只在对局内可用，种类切换会先撤掉旧类型，所以不会同时挂着两种道具效果，数量在已有堆叠上继续加。列表共十四种：炸弹/闪电锤/鸡腿/烈酒/气泡/魔王锤/火箭/定时炸弹/鞭炮/传送卷轴/钥匙(银色)/钥匙(金色)/钥匙(紫色)/阵营小旗；圣水在这一版配置里没有类型状态添加行，未列入' },
  { g: 'param', k: '分数/击杀数/连击数', v: '击杀数与连击数改完要再击杀一次才刷新显示；分数按当局结算读取' },
  { g: 'param', k: '坐标', v: '填 X、Y 后点定位；地图最左 141、最右 187、最上 187、最下 141，中心 164,164；改完移动一下人物才刷新位置' },
  { g: 'param', k: '吸人', v: '八方向：按目标顺序环绕自身排开；指定方向：全部集中到所选方向。距离 0–100（地图坐标格），默认 1.6，持续生效，自己自动排除；换参数点应用即可，无需先关闭' },
  { g: 'param', k: '锁定体力', v: '每 50ms 把体力回满到上限，持续生效' },
  { g: 'param', k: '快刀', v: '每 50ms 把攻击状态字节写成固定值，不需要连点' },
  { g: 'param', k: '僵尸跳', v: '代码补丁：把「已落地」标志的置 1 改成减 1，空中可以继续起跳；关闭时按原字节写回' },
  { g: 'param', k: '凝固空气', v: '代码补丁：让下坠/空气阻力那段函数的入口直接返回，人物浮空不落；关闭时按原字节写回' },
  { g: 'param', k: '道具无间隔', v: '改掉使用道具后进入冷却的那一次调用，开关都只在对局内生效，关闭立即写回原字节；不改变道具数量与种类' },
  { g: 'param', k: '负数输入', v: '血量 / 上限 / 分数 / 等级 / 道具数 这些整数字段一律不接受负数：填负数会被按 0 写入（等级按 1），并弹提示。移速、普攻距离、拾取范围、人物大小、坐标是浮点字段，可以填小数；坐标允许负数，因为地图原点不在左上角' },
  { g: 'param', k: '熟练度', v: '修改死亡数、击败数、助攻数为负数可以控制结算英雄熟练度，具体数值自行摸索' },
  { g: 'param', k: '无限选BUFF', v: '开启后等级顶到最高档、每选一手自动回退再出卡，同时接管选卡函数：卡不管点哪一张都会按界面上那三张真实建到英雄身上，不再受等级槽位数限制。关闭立即写回原字节' },
  { g: 'param', k: '技能档位', v: '技等 / 技能档位就是 HUD 等级减一，决定当前能出到第几档卡；改成 8 等于把等级顶满' },
]

const keyNotes = computed(() => NOTES.filter((n) => n.g === 'key'))
const paramNotes = computed(() => NOTES.filter((n) => n.g === 'param'))



function onKey(e) {
  if (e.key === 'Escape') zoom.value = false
}
onMounted(() => window.addEventListener('keydown', onKey))
onBeforeUnmount(() => window.removeEventListener('keydown', onKey))
</script>

<template>
  <div class="st">
    <!-- ── 作者与版本 ── -->
    <div class="pane author">
      <button class="qr" type="button" title="点开放大" @click="zoom = true">
        <img :src="rewardUrl" alt="赞赏码" />
        <span class="qr-zoom">
          <Icon name="search" :size="11" :w="1.8" />
        </span>
      </button>

      <div class="au">
        <div class="au-line">
          <span class="au-k">作者</span>
          <span class="au-name">郝郝</span>
          <span class="tag acc">v{{ version }}</span>
        </div>
        <p class="au-free">
          <Icon name="check" :size="10" :w="2.2" />
          <span>完全免费，请勿倒卖</span>
        </p>
        <p class="au-sub">打赏随意 · 点二维码可放大</p>
      </div>

      <span class="au-sep"></span>

      <div class="ct">
        <button type="button" class="ct-row" title="点击复制作者 QQ" @click="copy(AUTHOR_QQ, '作者 QQ')">
          <span class="ct-k">作者QQ</span>
          <span class="ct-v">{{ AUTHOR_QQ }}</span>
          <span class="ct-do">复制</span>
        </button>
        <button type="button" class="ct-row" title="点击复制群号" @click="copy(GROUP_NO, '群号')">
          <span class="ct-k">交流群</span>
          <span class="ct-v">{{ GROUP_NO }}</span>
          <span class="ct-do">复制</span>
        </button>
        <button type="button" class="ct-join" :title="GROUP_URL" @click="openGroup">
          <span>点击加入群聊「阴暗的小屋」</span>
          <Icon name="chev" :size="10" :w="2" class="ct-arrow" />
        </button>
      </div>
    </div>

    <div ref="scroller" class="st-scroll">
      <div class="pane scale-pane">
        <div class="scale-heading">
          <label for="ui-scale">界面缩放</label>
          <output for="ui-scale">{{ uiScale }}%</output>
          <button type="button" class="scale-reset" @click="resetScale">重置</button>
        </div>
        <input id="ui-scale" v-model.number="uiScale" type="range" min="75" max="150" step="5"
          :style="{ '--pct': scalePct + '%' }"
          aria-label="界面 DPI 缩放" :aria-valuetext="uiScale + '%'" @input="applyScale" />
        <div class="scale-caption"><span>75%</span><span>仅缩放组件 · 窗口固定 800 × 600</span><span>150%</span></div>
      </div>
      <!-- ── 快捷键 ── -->
      <div class="pane sheet">
        <div class="pane-hd">
          <Icon name="key" :size="12" :w="1.7" />
          <span class="hd-title">快捷键</span>
          <span class="hd-fill"></span>
          <span class="hd-meta">{{ keyNotes.length }} 项</span>
        </div>
        <div class="sheet-bd">
          <div v-for="(n, i) in keyNotes" :key="'k' + i" class="nrow">
            <span class="n-k">{{ n.k }}</span>
            <span class="n-v">{{ n.v }}</span>
          </div>
        </div>
      </div>

      <!-- ── 功能参数 ── -->
      <div class="pane sheet">
        <div class="pane-hd">
          <Icon name="sliders" :size="12" :w="1.7" />
          <span class="hd-title">功能参数</span>
          <span class="hd-fill"></span>
          <span class="hd-meta">{{ paramNotes.length }} 项</span>
        </div>
        <div class="sheet-bd">
          <div v-for="(n, i) in paramNotes" :key="'p' + i" class="nrow">
            <span class="n-k">{{ n.k }}</span>
            <span class="n-v">{{ n.v }}</span>
          </div>
        </div>
      </div>


    </div>

    <!-- ── 赞赏码放大：全窗口仅有的第二处柔光玻璃 ── -->
    <transition name="qr">
      <div v-if="zoom" class="qr-mask" @click="zoom = false">
        <div class="qr-card" @click.stop>
          <img class="qr-big" :src="rewardUrl" alt="赞赏码" />
          <span class="qr-hint">Esc 或点击空白处关闭</span>
        </div>
      </div>
    </transition>
  </div>
</template>

<style scoped>
.st {
  display: flex;
  height: 100%;
  flex-direction: column;
  gap: var(--sp-2);
  padding: var(--sp-2);
}

.scale-pane {
  flex: none;
  padding: 12px 16px;
}
.scale-heading { display: flex; align-items: center; gap: 12px; font-size: 13px; }
.scale-heading label { flex: 1; font-weight: 600; }
.scale-heading output { color: var(--acc); font-variant-numeric: tabular-nums; }
.scale-reset { padding: 3px 8px; border: 1px solid var(--edge); border-radius: var(--r-sm); color: inherit; background: var(--input); cursor: pointer; }
#ui-scale { display: block; width: 100%; margin: 12px 0 6px; accent-color: var(--acc); cursor: pointer; }
#ui-scale:focus-visible { outline: 2px solid var(--acc); outline-offset: 3px; }
.scale-caption { display: flex; justify-content: space-between; font-size: 12px; color: var(--t2); }

/* ── 作者条 ── */
.author {
  display: flex;
  height: 88px;
  flex: none;
  flex-direction: row;
  align-items: center;
  gap: var(--sp-3);
  padding: 0 var(--sp-3);
}

.qr {
  position: relative;
  display: block;
  width: 56px;
  height: 56px;
  flex: none;
  overflow: hidden;
  border: 1px solid var(--edge);
  border-radius: var(--r-sm);
  background: var(--input);
  transition: border-color var(--d-btn) var(--e-out);
}

/* 原图是 1280×1280 的整张卡片。白色二维码底板实测在 (374,200)-(904,730)，
   即 530px 见方、中心 (639,465)。缩略图放大到 136px（530→56）后，
   左上角要落在 (-40,-21)，二维码才正好铺满 56px 的方框。 */
.qr > img {
  position: absolute;
  top: -21px;
  left: -40px;
  width: 136px;
  max-width: none;
  height: 136px;
  object-fit: cover;
  transition: transform var(--d-sw) var(--e-out);
}

.qr:hover {
  border-color: var(--acc-line);
}

.qr:hover > img {
  transform: scale(1.04);
}

.qr:hover {
  border-color: var(--acc-line);
}

.qr:hover > img {
  transform: scale(1.04);
}

/* 悬停才出现的放大提示，常驻会抢正文注意力 */
.qr-zoom {
  position: absolute;
  inset: 0;
  display: grid;
  place-items: center;
  background: rgba(6, 9, 12, 0.62);
  color: var(--t1);
  opacity: 0;
  transition: opacity var(--d-btn) var(--e-out);
}

.qr:hover .qr-zoom {
  opacity: 1;
}

.au {
  display: flex;
  min-width: 0;
  flex: 1;
  flex-direction: column;
  gap: 4px;
}

.au-line {
  display: flex;
  align-items: center;
  gap: 6px;
}

.au-k {
  color: var(--t3);
  font-size: var(--fs-xs);
  letter-spacing: 0.06em;
}

.au-name {
  color: var(--t1);
  font-size: var(--fs-md);
  font-weight: 600;
  letter-spacing: 0.02em;
}

/* 免费声明：比正文高一档亮度 + 蓝色钩子，第一眼就能看到，但不做成横幅抢焦点 */
.au-free {
  display: flex;
  align-items: center;
  gap: 4px;
  margin: 0;
  color: var(--acc);
  font-size: var(--fs-xs);
  font-weight: 600;
  letter-spacing: 0.02em;
}

.au-sub {
  margin: 0;
  color: var(--t3);
  font-size: var(--fs-xs);
}

/* 竖向分隔：把「作者」和「联系方式」两组信息在视觉上切开。
   两端渐隐，不做成一根通到底的硬线，跟窗口里其它分隔条一个性格。 */
.au-sep {
  width: 1px;
  align-self: stretch;
  flex: none;
  margin: 18px 0;
  background: linear-gradient(180deg, rgba(78, 143, 208, 0), rgba(78, 143, 208, 0.26) 20%, rgba(78, 143, 208, 0.26) 80%, rgba(78, 143, 208, 0));
}

/* ── 联系方式 ──
   两行号码 + 一行加群按钮。号码行整行可点（复制），右侧「复制」只是提示，
   不是独立热区，所以 hover 范围更大、也不会出现点到空隙没反应的情况。 */
.ct {
  display: flex;
  width: 252px;
  flex: none;
  flex-direction: column;
  gap: 4px;
}

.ct-row {
  display: flex;
  align-items: center;
  gap: 6px;
  padding: 1px 7px;
  border: 1px solid var(--edge-soft);
  border-radius: var(--r-sm);
  background: var(--input);
  color: inherit;
  font: inherit;
  line-height: 1.55;
  text-align: left;
  cursor: pointer;
  transition:
    border-color var(--d-btn) var(--e-out),
    background var(--d-btn) var(--e-out);
}

.ct-row:hover {
  border-color: var(--acc-line);
  background: var(--s3);
}

.ct-k {
  flex: none;
  color: var(--t3);
  font-size: var(--fs-xs);
}

.ct-v {
  flex: 1;
  color: var(--t1);
  font-size: var(--fs-xs);
  font-variant-numeric: tabular-nums;
  letter-spacing: 0.05em;
  user-select: text;
}

.ct-do {
  flex: none;
  color: var(--acc);
  font-size: var(--fs-xs);
  opacity: 0.88;
  transition: opacity var(--d-btn) var(--e-out);
}

.ct-row:hover .ct-do,
.ct-row:focus-visible .ct-do {
  opacity: 1;
}

.ct-row:focus-visible,
.ct-join:focus-visible {
  outline: 2px solid var(--acc-line);
  outline-offset: 2px;
}

.ct-join {
  display: flex;
  align-items: center;
  justify-content: center;
  gap: 3px;
  padding: 2px 7px;
  border: 1px solid var(--acc-line);
  border-radius: var(--r-sm);
  background: linear-gradient(180deg, rgba(78, 143, 208, 0.17), rgba(78, 143, 208, 0.06));
  color: var(--t1);
  font: inherit;
  font-size: var(--fs-xs);
  line-height: 1.55;
  cursor: pointer;
  transition:
    border-color var(--d-btn) var(--e-out),
    background var(--d-btn) var(--e-out);
}

.ct-join:hover {
  border-color: var(--acc-hi);
  background: linear-gradient(180deg, rgba(78, 143, 208, 0.27), rgba(78, 143, 208, 0.11));
}

/* 复用 chev（向下）旋转成指向右，表示「会跳到外部」 */
.ct-arrow {
  flex: none;
  transform: rotate(-90deg);
}

/* ── 界面缩放滑块 ──
   参照桌面软件（Win11 / HyperOS 那一路）的做法重做，不用原生外观：
   轨道 = 6px 胶囊，未激活是低对比深灰，激活是蓝色渐变，两者靠渐隐过渡、不留分界线；
   拇指 = 14px 圆形，浅色主体 + 1px 蓝描边 + 克制外发光；
   交互只有 transform / box-shadow，缓动走 --e-out，避免网页控件那种生硬跳变。 */
.scale-pane #ui-scale {
  -webkit-appearance: none;
  appearance: none;
  width: 100%;
  height: 20px;
  margin: 6px 0 2px;
  background: transparent;
  cursor: pointer;
}

/* 轨道：一层底色 + 一层「到 --pct 为止」的蓝色渐变。
   蓝色末尾用 14px 的渐隐区收尾，边界自然，不会出现硬边。 */
.scale-pane #ui-scale::-webkit-slider-runnable-track {
  height: 6px;
  border: none;
  border-radius: var(--r-pill);
  background:
    linear-gradient(90deg,
      var(--acc-lo) 0,
      var(--acc-hi) calc(var(--pct, 0%) - 14px),
      var(--acc-hi) var(--pct, 0%),
      rgba(78, 143, 208, 0) var(--pct, 0%)),
    var(--s3);
  box-shadow:
    inset 0 1px 1px rgba(0, 0, 0, 0.45),
    inset 0 -1px 0 rgba(255, 255, 255, 0.03);
}

/* 拇指：圆形，浅色主体 + 细蓝边；尺寸贴着轨道比例，不做大方块 */
.scale-pane #ui-scale::-webkit-slider-thumb {
  -webkit-appearance: none;
  appearance: none;
  width: 14px;
  height: 14px;
  margin-top: -4px; /* (轨道 6 - 拇指 14) / 2 */
  border-radius: 50%;
  border: 1px solid rgba(111, 169, 227, 0.9);
  background: linear-gradient(180deg, #ffffff 0, #e8f1fa 55%, #cfdeec 100%);
  box-shadow:
    0 1px 2px rgba(0, 0, 0, 0.5),
    0 0 0 0 rgba(78, 143, 208, 0.22),
    0 0 6px rgba(78, 143, 208, 0.22);
  transform: scale(1);
  transition:
    transform 140ms var(--e-out),
    box-shadow 180ms var(--e-out),
    border-color 180ms var(--e-out);
}

/* 悬停：放大一点点 + 一圈柔和光晕，不铺满霓虹 */
.scale-pane #ui-scale:hover::-webkit-slider-thumb {
  border-color: var(--acc-hi);
  transform: scale(1.12);
  box-shadow:
    0 1px 3px rgba(0, 0, 0, 0.5),
    0 0 0 5px rgba(78, 143, 208, 0.14),
    0 0 10px rgba(78, 143, 208, 0.3);
}

/* 按下/拖动：轻微回缩，跟手反馈 */
.scale-pane #ui-scale:active::-webkit-slider-thumb {
  transform: scale(0.94);
  box-shadow:
    0 1px 2px rgba(0, 0, 0, 0.55),
    0 0 0 7px rgba(78, 143, 208, 0.16);
}

.scale-pane #ui-scale:focus {
  outline: none;
}

/* 键盘聚焦才显示焦点环，鼠标点击不显示 */
.scale-pane #ui-scale:focus-visible::-webkit-slider-thumb {
  box-shadow:
    0 0 0 2px var(--s1),
    0 0 0 3px var(--acc-line),
    0 0 8px rgba(78, 143, 208, 0.25);
}

/* 数值读数：变化时给一点颜色过渡，避免数字硬跳 */
.scale-heading output {
  min-width: 46px;
  text-align: right;
  transition: color var(--d-btn) var(--e-out);
}

/* ── 说明区 ── */
.st-scroll {
  display: flex;
  min-height: 0;
  flex: 1;
  flex-direction: column;
  gap: var(--sp-2);
  overflow-y: auto;
  padding-right: 2px;
  padding-bottom: 2px;
  -webkit-mask-image: linear-gradient(to bottom, #000 calc(100% - 14px), transparent 100%);
  mask-image: linear-gradient(to bottom, #000 calc(100% - 14px), transparent 100%);
}

.sheet {
  flex: none;
}

.sheet-bd {
  display: flex;
  flex-direction: column;
  padding: 2px var(--sp-3) 6px;
}

.nrow {
  display: grid;
  grid-template-columns: 64px 1fr;
  gap: var(--sp-2);
  padding: 4px 0;
  border-top: 1px solid var(--edge-soft);
}

.nrow:first-child {
  border-top: none;
}

.n-k {
  color: var(--t1);
  font-size: var(--fs-xs);
  font-weight: 600;
}

.n-v {
  color: var(--t2);
  font-size: var(--fs-xs);
  line-height: 1.55;
  word-break: break-word;
  user-select: text;
}

.n-todo {
  color: var(--warn);
}

/* ── 赞赏码弹层 ── */
.qr-mask {
  position: fixed;
  inset: 0;
  z-index: 70;
  display: grid;
  place-items: center;
  background: rgba(6, 9, 12, 0.78);
  backdrop-filter: blur(10px) saturate(1.05);
  -webkit-backdrop-filter: blur(10px) saturate(1.05);
  cursor: zoom-out;
}

.qr-card {
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: var(--sp-2);
  cursor: default;
}

.qr-big {
  max-width: 78vw;
  max-height: 74vh;
  border: 1px solid var(--edge-strong);
  border-radius: var(--r);
  background: #fff;
  box-shadow: var(--sh-float);
}

.qr-hint {
  color: var(--t3);
  font-size: var(--fs-xs);
}

.qr-enter-active {
  transition: opacity var(--d-modal) var(--e-out);
}

.qr-leave-active {
  transition: opacity 140ms var(--e-inout);
}

.qr-enter-from,
.qr-leave-to {
  opacity: 0;
}

.qr-enter-active .qr-card {
  transition: transform var(--d-modal) var(--e-out);
}

.qr-enter-from .qr-card {
  transform: scale(0.98);
}
</style>
