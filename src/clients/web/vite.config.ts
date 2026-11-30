import react from '@vitejs/plugin-react';
import { defineConfig } from 'vitest/config';

/**
 * Same-origin dev/preview proxy onto the local API (Aspire profile uses port 5255).
 *
 * `changeOrigin: false` keeps the browser's original `Host` header. With no `PublicBaseUrl` in
 * dev, `RoomsEndpoints.BuildJoinUrl` falls back to the request host, so the stage QR encodes the
 * client's own origin — e.g. `http://<dev-LAN-IP>:5173/remote?code=…` for the `dev:lan`
 * phone-testing flow instead of the unreachable proxy target. A configured `PublicBaseUrl` still
 * wins (production/self-host). Preview shares this object, so its proxied `Host` changes too; no
 * spec asserts QR payloads, so that is accepted.
 */
const apiProxy = {
  '/api': {
    target: 'http://127.0.0.1:5255',
    changeOrigin: false,
  },
  '/hubs': {
    target: 'http://127.0.0.1:5255',
    changeOrigin: false,
    ws: true,
  },
};

export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    strictPort: true,
    proxy: apiProxy,
  },
  preview: {
    port: 4173,
    strictPort: true,
    proxy: apiProxy,
  },
  test: {
    // Renderer unit tests are DOM-less (pure math/state), so node is enough.
    environment: 'node',
    include: ['src/**/*.test.{ts,tsx}'],
  },
});
