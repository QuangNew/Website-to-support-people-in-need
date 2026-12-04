import { defineConfig, loadEnv } from 'vite'
import react from '@vitejs/plugin-react'
import { execFileSync } from 'node:child_process'
import { readFileSync } from 'node:fs'

function buildCommit(): string | null {
  if (process.env.GITHUB_SHA) return process.env.GITHUB_SHA;
  try {
    return execFileSync('git', ['rev-parse', 'HEAD'], { encoding: 'utf8' }).trim();
  } catch {
    return null;
  }
}

function resolveOrigin(url: string | undefined): string | null {
  if (!url) return null;
  try {
    const parsed = new URL(url.trim());
    return parsed.protocol === 'http:' || parsed.protocol === 'https:' ? parsed.origin : null;
  } catch {
    return null;
  }
}

// const BACKEND = 'http://localhost:5164';
const BACKEND = 'https://reliefconnect-api.azurewebsites.net';

// https://vite.dev/config/
export default defineConfig(({ mode }) => {
  const env = loadEnv(mode, process.cwd(), 'VITE_');
  const configuredTileUrl = env.VITE_BASEMAP_TILE_URL?.trim() || '';
  const tileOrigin = resolveOrigin(configuredTileUrl);
  const apiOrigin = resolveOrigin(env.VITE_API_URL);

  return {
  define: {
    __BASEMAP_TILE_URL__: JSON.stringify(configuredTileUrl),
  },
  plugins: [
    react(),
    {
      name: 'preload-map-assets',
      transformIndexHtml: {
        order: 'post',
        handler(html) {
          let nextHtml = html;
          if (tileOrigin && tileOrigin !== 'https://tiles.versatiles.org') {
            nextHtml = nextHtml.replaceAll('https://tiles.versatiles.org', tileOrigin);
          }

          const tags: Array<{ tag: string; attrs: Record<string, string | boolean>; injectTo: 'head' }> = [];
          if (apiOrigin) {
            tags.push({
              tag: 'link',
              attrs: { rel: 'preconnect', href: apiOrigin, crossorigin: true },
              injectTo: 'head',
            });
          }

          return { html: nextHtml, tags };
        },
      },
    },
    {
      name: 'record-build-revision',
      generateBundle() {
        const manifest = JSON.parse(readFileSync(new URL('./package.json', import.meta.url), 'utf8'));
        this.emitFile({
          type: 'asset',
          fileName: 'build-info.json',
          source: JSON.stringify({
            commit: buildCommit(),
            builtAt: new Date().toISOString(),
            maplibreVersion: manifest.dependencies['maplibre-gl'],
            basemapProvider: configuredTileUrl ? 'custom-shortbread' : 'versatiles-osm',
          }),
        });
      },
    },
    // Fix: leaflet.markercluster is a UMD plugin whose browser-global branch calls
    // factory(globalThis.L). Rolldown (Vite 8) outputs ESM chunks where `module` is
    // undefined, so the CJS branch is never taken and globalThis.L is never set →
    // ReferenceError: L is not defined at startup.
    // Solution: prepend an ESM import of leaflet + globalThis.L assignment to the
    // markercluster source so the global is set before the UMD IIFE executes.
    {
      name: 'fix-leaflet-markercluster-umd',
      transform(code: string, id: string) {
        const normalizedId = id.replace(/\\/g, '/');
        if (!normalizedId.endsWith('/node_modules/leaflet.markercluster/dist/leaflet.markercluster.js')) {
          return null;
        }

        return {
          code: `import _L from 'leaflet';\nif (typeof globalThis !== 'undefined') globalThis.L = _L;\n` + code,
          map: null,
        };
      },
    },
  ],
  server: {
    // Allow VS Code dev tunnels (devtunnels.ms) and GitHub Codespaces
    allowedHosts: ['.devtunnels.ms', '.github.dev', '.githubpreview.dev'],
    proxy: {
      '/api': {
        target: BACKEND,
        changeOrigin: true,
        configure: (proxy) => {
          proxy.on('error', (_err, _req, res) => {
            // res can be ServerResponse or Socket depending on the request type
            const httpRes = res as import('http').ServerResponse;
            if (typeof httpRes.writeHead === 'function' && !httpRes.headersSent) {
              httpRes.writeHead(503, { 'Content-Type': 'application/json' });
              httpRes.end(JSON.stringify({ message: 'Backend starting, please wait…' }));
            }
          });
        },
      },
      '/hubs': {
        target: BACKEND,
        changeOrigin: true,
        ws: true,
        configure: (proxy) => {
          proxy.on('error', () => { /* suppress ECONNREFUSED noise while backend boots */ });
        },
      },
      '/health': { target: BACKEND, changeOrigin: true },
    },
  },
  build: {
    // Vite 8 defaults CSS minification to lightningcss when JS minify is enabled.
    // That currently drops the standard backdrop-filter when a -webkit fallback is
    // present, making glass surfaces look more transparent in production builds.
    cssMinify: false,
    rollupOptions: {
      output: {
        manualChunks(id) {
          if (id.includes('node_modules')) {
            if (id.includes('react') || id.includes('react-dom') || id.includes('react-router-dom')) {
              return 'react-vendor';
            }
            if (id.includes('leaflet') || id.includes('maplibre-gl')) {
              return 'map-vendor';
            }
          }
        },
      },
    },
  },
  };
})
