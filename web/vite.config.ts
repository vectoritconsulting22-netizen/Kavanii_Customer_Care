import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

// The API runs on http://localhost:5080 in Development (see src/Kavanii.BackOffice.Api/Properties/launchSettings.json).
const api = process.env.BACKOFFICE_API ?? 'http://localhost:5080';

export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    strictPort: true,
    proxy: {
      '/api': api,
      '/connect': api,
      '/health': api,
      '/hubs': { target: api, ws: true },
    },
  },
  build: {
    // On Vercel (which sets VERCEL=1) the screens are served by Vercel from web/dist and /api is forwarded to the API
    // (see vercel.json). Everywhere else there's one deployable: the API serves the built app from its wwwroot folder.
    outDir: process.env.VERCEL ? 'dist' : '../src/Kavanii.BackOffice.Api/wwwroot',
    emptyOutDir: true,
    sourcemap: false,
  },
});
