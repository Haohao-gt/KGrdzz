import { ref } from 'vue'

/**
 * 动效基础设施。
 * - reduced：系统「减少动态效果」开关的实时状态，所有动效都读它，不做一次性快照。
 * - stagger：列表错峰入场延迟，封顶 9 项，避免长列表把总时长拖成几百毫秒。
 * - 不引入任何动画库：时长与缓动的真源在 style.css 的 --d-* / --e-* token 里。
 */

const mq =
  typeof window !== 'undefined' && window.matchMedia
    ? window.matchMedia('(prefers-reduced-motion: reduce)')
    : null

export const reduced = ref(mq ? mq.matches : false)

if (mq) {
  const sync = (e) => {
    reduced.value = e.matches
  }
  if (mq.addEventListener) mq.addEventListener('change', sync)
  else if (mq.addListener) mq.addListener(sync)
}

/** 第 i 项的入场延迟（毫秒）。 */
export function stagger(i, step = 22, cap = 9) {
  return Math.min(Math.max(i, 0), cap) * step
}

/** 直接可绑到 :style 的延迟对象；reduced 时返回空对象。 */
export function staggerStyle(i, step = 22, cap = 9) {
  if (reduced.value) return {}
  return { transitionDelay: stagger(i, step, cap) + 'ms' }
}

/** 按 reduced 决定实际时长；用于 JS 侧计时（如成功态保持时间）。 */
export function dur(ms) {
  return reduced.value ? 0 : ms
}
