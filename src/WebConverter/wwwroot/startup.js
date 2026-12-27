// Restore the route encoded by 404.html before Blazor reads the URL.
// Single Page Apps for GitHub Pages (MIT), https://github.com/rafgraph/spa-github-pages
if (location.search.startsWith('?/')) {
    const route = location.search.slice(1).split('&').map(part => part.replaceAll('~and~', '&')).join('?');
    history.replaceState(null, '', location.pathname.slice(0, -1) + route + location.hash);
}

const theme = document.documentElement.dataset;
const darkMode = matchMedia('(prefers-color-scheme: dark)');
function applySystemTheme() {
    theme.bsTheme = darkMode.matches ? 'dark' : 'light';
}
applySystemTheme();
darkMode.addEventListener('change', applySystemTheme);

const overlay = navigator.windowControlsOverlay;
if (overlay) {
    function sizeTitlebar() {
        const style = document.documentElement.style;
        if (!overlay.visible) {
            style.removeProperty('--titlebar-area-height');
            return;
        }

        // innerWidth follows page zoom, outerWidth doesn't. Round the 16px
        // reference font in screen pixels to absorb small window frame differences.
        const displayScale = window.devicePixelRatio * window.innerWidth / window.outerWidth;
        const fontPixels = Math.round(16 * displayScale);
        const referenceHeight = 2 * fontPixels / window.devicePixelRatio;

        // Chromium rounds the overlay up to whole CSS pixels. Only compensate
        // near the standard Windows title bar height, otherwise use env().
        const { height } = overlay.getTitlebarAreaRect();
        if (Math.abs(height - referenceHeight) <= Math.max(1, referenceHeight / 32))
            style.setProperty('--titlebar-area-height', referenceHeight + 'px');
        else
            style.removeProperty('--titlebar-area-height');
    }

    sizeTitlebar();
    overlay.addEventListener('geometrychange', sizeTitlebar);
    window.addEventListener('resize', sizeTitlebar);
}

document.body.classList.remove('body-dummy');
globalThis.toggleTheme = () => {
    theme.bsTheme = theme.bsTheme === 'dark' ? 'light' : 'dark';
};

Blazor.start({
    loadBootResource(type, name) {
        // The SDK emits the fingerprinted dotnet.js URL in the preload link.
        if (type === 'dotnetjs' && name === 'dotnet.js')
            return document.querySelector('link[rel="preload"][as="script"][href^="_framework/dotnet."]').href;
        return null;
    }
});

if ('serviceWorker' in navigator) {
    try {
        await navigator.serviceWorker.register('service-worker.js', { updateViaCache: 'none' });
    } catch (error) {
        console.warn('Offline conversion unavailable.', error);
    }
}
