import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'
import path from 'node:path'
import { fileURLToPath } from 'node:url'

const __dirname = path.dirname(fileURLToPath(import.meta.url))

// https://vite.dev/config/
export default defineConfig({
  plugins: [react()],
  server: {
    // Forward API calls to the .NET workspace backend (cd backend; dotnet run --project EstateTrack.Api).
    proxy: {
      '/api': process.env.ESTATE_API_URL || 'http://127.0.0.1:8788',
    },
  },
  preview: {
    proxy: {
      '/api': process.env.ESTATE_API_URL || 'http://127.0.0.1:8788',
    },
  },
  resolve: {
    alias: {
      '@': path.resolve(__dirname, './src'),
      components: path.resolve(__dirname, './components'),
    },
  },
})
