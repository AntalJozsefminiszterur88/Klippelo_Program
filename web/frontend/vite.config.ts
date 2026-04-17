import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

// https://vite.dev/config/
export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    proxy: {
      '/api': {
        target: 'http://localhost:5188',
        changeOrigin: true,
      },
    },
  },
  build: {
    outDir: '../backend/src/Klipper.Web.Api/wwwroot',
    emptyOutDir: true,
  },
})
