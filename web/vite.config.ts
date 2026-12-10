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
      '/widget': api,
      '/hubs': { target: api, ws: true },
    },
  },
  build: {
    // One deployable: the API serves the built app from its wwwroot folder.
    outDir: '../src/Kavanii.BackOffice.Api/wwwroot',
    emptyOutDir: true,
    sourcemap: false,
  },
});
