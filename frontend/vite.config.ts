import react from '@vitejs/plugin-react'
import { resolve } from 'node:path'
import { defineConfig, type Plugin } from 'vite'

// Counts visits with Cloudflare Web Analytics (no cookies; see the numbers at dash.cloudflare.com > Web Analytics).
// Added to the built site's main page only: not to `npm run dev`, and not to the sign-in page (redirect.html).
// The token isn't a secret: it's visible in the page.
const webAnalytics: Plugin = {
  name: 'cloudflare-web-analytics',
  apply: 'build',
  transformIndexHtml: (_html, ctx) =>
    ctx.path === '/index.html'
      ? [
          {
            tag: 'script',
            attrs: {
              type: 'module',
              src: 'https://static.cloudflareinsights.com/beacon.min.js',
              'data-cf-beacon': '{"token": "192097d25164404484440d0a9ee93b05"}',
            },
            injectTo: 'body',
          },
        ]
      : [],
}

// https://vite.dev/config/
export default defineConfig({
  plugins: [react(), webAnalytics],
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
