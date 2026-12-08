/// <reference types="vitest/config" />
import { defineConfig } from 'vite'
import { devtools } from '@tanstack/devtools-vite'

import { tanstackStart } from '@tanstack/react-start/plugin/vite'

import viteReact from '@vitejs/plugin-react'
import tailwindcss from '@tailwindcss/vite'

const config = defineConfig(({ command }) => ({
  resolve: { tsconfigPaths: true },
  plugins: [
    // devtools 插件只挂在 dev server 上。它的浏览器与服务端 console 双向转发是可重入的：
    // 处理转发时打出的日志会再次进入管道，一条告警就能滚成无限循环把磁盘写满，
    // 所以 consolePiping 必须保持关闭，也不要让这个插件出现在构建路径上。
    ...(command === 'serve' ? [devtools({ consolePiping: { enabled: false } })] : []),
    tailwindcss(),
    tanstackStart(),
    viteReact(),
  ],
  test: {
    // 钉一个非东八区：凡仍按运行时本地时区取墙钟的代码，测试会直接失败。
    env: { TZ: 'America/New_York' },
  },
}))

export default config
