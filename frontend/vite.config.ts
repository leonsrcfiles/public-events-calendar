import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

// https://vite.dev/config/
export default defineConfig({
  plugins: [react()],
  resolve: {
    // Use a single copy of React for the app and its libraries
    dedupe: ['react', 'react-dom'],
  },
})
