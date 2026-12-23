self.importScripts('./service-worker-assets.js');
self.addEventListener('install', event => event.waitUntil(onInstall(event)));
self.addEventListener('activate', event => event.waitUntil(onActivate(event)));
self.addEventListener('fetch', event => {
    if (event.request.method === 'POST' && event.request.url === new URL('receive-webshare', baseUrl).href) {
        const incoming = receiveShare(event.request);
        event.respondWith(incoming.then(share => share.response));
        event.waitUntil(incoming.then(share => share.delivered));
    } else if (event.request.method === 'GET') {
        event.respondWith(onFetch(event));
    }
});
self.addEventListener('message', event => {
    if (event.origin !== self.location.origin || event.source?.type !== 'window') return;

    if (event.data?.type === 'check-offline') {
        event.waitUntil(caches.match(new URL('index.html', baseUrl), { cacheName }).then(ready => {
            if (ready) event.source.postMessage({ type: 'offline-ready' });
        }));
    }
    if (event.data?.type === 'receive-webshare') {
        const { id } = event.data;
        const entry = shares.get(id);
        event.source.postMessage({ type: 'shared-pdf', id, file: entry?.file });
        entry?.finish();
    }
});

const cacheNamePrefix = `pdftoimage-${self.registration.scope}-`;
const cacheName = `${cacheNamePrefix}${self.assetsManifest.version}`;
const offlineAssetsInclude = [/\.dll$/, /\.pdb$/, /\.wasm$/, /\.html$/, /\.js$/, /\.json$/, /\.css$/, /\.woff2?$/, /\.svg$/, /\.png$/, /\.webp$/, /\.jpe?g$/, /\.gif$/, /\.ico$/, /\.blat$/, /\.dat$/, /\.ttf$/, /\.webmanifest$/];
const offlineAssetsExclude = [/^service-worker\.js$/, /^(screenshots|windows11|android|ios)\//];

const baseUrl = new URL(self.registration.scope);
const manifestUrlList = self.assetsManifest.assets.map(asset => new URL(asset.url, baseUrl).href);

async function onInstall(event) {
    console.info('Service worker: Install');

    // Fetch and cache all matching items from the assets manifest
    const assetsRequests = self.assetsManifest.assets
        .filter(asset => offlineAssetsInclude.some(pattern => pattern.test(asset.url)))
        .filter(asset => !offlineAssetsExclude.some(pattern => pattern.test(asset.url)))
        .map(asset => new Request(asset.url, { integrity: asset.hash, cache: 'no-cache' }));
    await caches.open(cacheName).then(cache => cache.addAll(assetsRequests));
}

async function onActivate(event) {
    console.info('Service worker: Activate');

    // Older versions used an origin-wide prefix. Only migrate this app's own cache.
    const cacheKeys = await caches.keys();
    await Promise.all(cacheKeys.map(async key => {
        if (key === cacheName) return;
        const legacy = key.startsWith('offline-cache-')
            && await caches.match(new URL('index.html', baseUrl), { cacheName: key });
        if (legacy || key.startsWith(cacheNamePrefix)) await caches.delete(key);
    }));
}

async function onFetch(event) {
    // For all navigation requests, try to serve index.html from cache,
    // unless that request is for an offline resource.
    // If you need some URLs to be server-rendered, edit the following check to exclude those URLs
    const shouldServeIndexHtml = event.request.mode === 'navigate'
        && !manifestUrlList.some(url => url === event.request.url);

    const request = shouldServeIndexHtml ? 'index.html' : event.request;
    const cache = await caches.open(cacheName);
    return await cache.match(request) || fetch(event.request);
}

// Keep each shared PDF in memory only until its own window picks it up.
const shares = new Map();
async function receiveShare(request) {
    const file = (await request.formData()).get('pdfs');
    const target = new URL(baseUrl);
    if (!(file instanceof File)) return { response: Response.redirect(target, 303) };

    const id = crypto.randomUUID();
    target.searchParams.set('shared', id);
    const delivered = new Promise(resolve => {
        function finish() {
            clearTimeout(timeout);
            shares.delete(id);
            resolve();
        }
        const timeout = setTimeout(finish, 60000);
        shares.set(id, { file, finish });
    });
    return { response: Response.redirect(target, 303), delivered };
}