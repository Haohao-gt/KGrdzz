import { createApp } from 'vue'
import './style.css'
import App from './App.vue'
import Icon from './components/Icon.vue'

const app = createApp(App)

/* 图标集全局注册：三个页面都用同一套线性图标，避免各自内联 SVG 出现粗细不一 */
app.component('Icon', Icon)

app.mount('#app')
