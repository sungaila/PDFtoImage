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
