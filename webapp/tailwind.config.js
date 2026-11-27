/** @type {import('tailwindcss').Config} */
export default {
  content: ['./index.html', './src/**/*.{vue,js}'],
  theme: {
    extend: {
      colors: {
        /* 与 style.css 的 :root token 一一对应（KGrdzz · 石墨深空）
           改这里的值等于改全局；未在此声明的 token 会被 Tailwind 静默丢弃 */
        /* 底色 */
        bg: '#0e1114',
        'bg-deep': '#090b0d',
        /* 表面四级：靠明度分层 */
        p1: '#14181c',
        p2: '#1a1f24',
        p3: '#22282e',
        p4: '#2a3138',
        input: '#0a0d0f',
        /* 线 */
        line: '#262d33',
        'line-2': '#1b2025',
        /* 文字三级 */
        t1: '#e6eaee',
        t2: '#97a1aa',
        t3: '#69737c',
        /* 唯一强调色（低饱和科技蓝） */
        accent: '#4e8fd0',
        'accent-hi': '#6fa9e3',
        'accent-press': '#3b78b4',
        'accent-ink': '#06111a',
        /* 语义色 */
        ok: '#4fae84',
        warn: '#d2a053',
        danger: '#ce6a72',

        /* ── 兼容别名：旧类名继续有效，指向新体系 ── */
        sky1: '#6fa9e3',
        sky2: '#4e8fd0',
        sky3: '#3b78b4',
        ink: '#0a0d0f',
        ink2: '#14181c',
        panel: '#14181c',
        panel2: '#1a1f24',
        deep: '#090b0d',
        gold: '#4e8fd0',
        gold2: '#6fa9e3',
        brown: '#06111a',
        cream: '#e6eaee',
        dim: '#97a1aa',
        mute: '#69737c',
        teal: '#6fa9e3',
        lav: '#a99bd0',
        purple: '#8b7bb8',
        coin: '#d2a053',
        orange: '#d2a053',
      },
      fontFamily: {
        sans: ['HarmonyOS Sans SC', 'Microsoft YaHei UI', 'Microsoft YaHei', 'Segoe UI', 'sans-serif'],
        mono: ['Consolas', 'Cascadia Mono', 'monospace'],
        serifroman: ['Times New Roman', 'serif'],
      },
      borderRadius: {
        xs: '3px',
        sm: '5px',
        DEFAULT: '7px',
        lg: '11px',
      },
    },
  },
  plugins: [],
}
