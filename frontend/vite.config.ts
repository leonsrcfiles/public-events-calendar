import react from '@vitejs/plugin-react'
import { resolve } from 'node:path'
import { defineConfig, type Plugin } from 'vite'
import { seoPages } from './seo/plugin.ts'

// Counts visits with Cloudflare Web Analytics (no cookies; see the numbers at dash.cloudflare.com > Web Analytics).
// Added to the built site's main page and the event pages (seo/): not to `npm run dev`, and not to the sign-in page
// (redirect.html).
// The token isn't a secret: it's visible in the page.
const ANALYTICS = {
  type: 'module',
  src: 'https://static.cloudflareinsights.com/beacon.min.js',
  'data-cf-beacon': '{"token": "192097d25164404484440d0a9ee93b05"}',
}
const analyticsHtml = `<script type="${ANALYTICS.type}" src="${ANALYTICS.src}" data-cf-beacon='${ANALYTICS['data-cf-beacon']}'></script>`

const webAnalytics: Plugin = {
  name: 'cloudflare-web-analytics',
  apply: 'build',
  transformIndexHtml: (_html, ctx) =>
    ctx.path === '/index.html'
      ? [
          {
            tag: 'script',
            attrs: ANALYTICS,
            injectTo: 'body',
          },
        ]
      : [],
}

// Connects to the public files' address (images, calendar data) while the page is still loading. Twice: browsers keep
// separate connections for pictures and for data read by the site's code.
let filesOrigin = ''
const connectEarly: Plugin = {
  name: 'connect-early',
  apply: 'build',
  configResolved(config) {
    const url = config.env.VITE_PUBLIC_DATA_URL as string | undefined
    filesOrigin = url ? new URL(url).origin : ''
  },
  transformIndexHtml: (_html, ctx) =>
    filesOrigin && ctx.path === '/index.html'
      ? [
          { tag: 'link', attrs: { rel: 'preconnect', href: filesOrigin }, injectTo: 'head' },
          { tag: 'link', attrs: { rel: 'preconnect', href: filesOrigin, crossorigin: true }, injectTo: 'head' },
        ]
      : [],
}

// https://vite.dev/config/
export default defineConfig({
  plugins: [react(), connectEarly, webAnalytics, seoPages(analyticsHtml)],
  resolve: {
    // Use a single copy of React for the app and its libraries
    dedupe: ['react', 'react-dom'],
  },
  server: {
    // In development, send /api requests to the ASP.NET backend
    proxy: {
      '/api': 'http://localhost:5065',
    },
  },
  build: {
    rollupOptions: {
      input: {
        main: resolve(import.meta.dirname, 'index.html'),
        redirect: resolve(import.meta.dirname, 'redirect.html'),
      },
    },
  },
})
