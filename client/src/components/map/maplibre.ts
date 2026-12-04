import { prewarm, setWorkerUrl } from 'maplibre-gl';
import maplibreWorkerUrl from 'maplibre-gl/dist/maplibre-gl-worker.mjs?worker&url';

// Bundle the MapLibre 6 worker and its imports into a same-origin production asset,
// then warm the worker pool immediately so it downloads in parallel with style assets.
setWorkerUrl(maplibreWorkerUrl);
if (typeof window !== 'undefined' && typeof Worker !== 'undefined') {
  prewarm();
}

export { maplibreGL } from '@maplibre/maplibre-gl-leaflet';
