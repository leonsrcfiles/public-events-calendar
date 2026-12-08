import react from '@vitejs/plugin-react'
import { resolve } from 'node:path'
import { defineConfig } from 'vite'

// https://vite.dev/config/
export default defineConfig({
  plugins: [react()],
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
