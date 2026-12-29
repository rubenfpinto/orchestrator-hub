import react from '@vitejs/plugin-react';
import { defineConfig } from 'vite';

const hub = process.env.ORCH_HUB_URL ?? 'http://127.0.0.1:4320';

export default defineConfig({
  plugins: [react()],
  // O Hub serve a interface já compilada a partir desta pasta.
  build: { outDir: '../server/Orchestrator.Hub/wwwroot', emptyOutDir: true },
  server: { proxy: { '/api': hub, '/hubs': { target: hub, ws: true } } },
});
