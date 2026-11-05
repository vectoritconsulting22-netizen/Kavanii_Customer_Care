import tailwindcss from '@tailwindcss/vite';
import react from '@vitejs/plugin-react';
import { defineConfig } from 'vite';

const apiProxy = {
  '/api': process.env['VITE_API_ORIGIN'] ?? 'http://localhost:3000',
  '/health': process.env['VITE_API_ORIGIN'] ?? 'http://localhost:3000',
};

export default defineConfig({
  plugins: [react(), tailwindcss()],
  server: { port: 5180, strictPort: true, proxy: apiProxy },
  preview: { port: 5180, strictPort: true, proxy: apiProxy },
});
