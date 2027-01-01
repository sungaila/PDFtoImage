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
    let pixelRatio = 0;
    let fontPixels = 0;
    let displayCheck;

    function applyFontSize() {
        // Only scale the contents. Windows supplies the full bar height via env().
        document.documentElement.style.setProperty('--titlebar-font-size', fontPixels / pixelRatio + 'px');
    }

    function checkDisplayScale() {
        // The overlay is rounded to CSS pixels and the frame can take one DIP.
        const { height } = overlay.getTitlebarAreaRect();
        const fits = size => Math.abs(height * pixelRatio - 2 * size) <= Math.max(pixelRatio, size / 16);
        if (fontPixels && fits(fontPixels)) return;

        const displayScale = pixelRatio * window.innerWidth / window.outerWidth;
        const candidate = Math.round(16 * displayScale);
        if (fits(candidate)) {
            fontPixels = candidate;
            applyFontSize();
        }
    }

    function sizeTitlebar() {
        // A width-only resize must never change the title bar's scale.
        const ratio = overlay.visible ? window.devicePixelRatio : 0;
        if (ratio === pixelRatio) return;
        pixelRatio = ratio;
        clearTimeout(displayCheck);

        if (!ratio) {
            fontPixels = 0;
            document.documentElement.style.removeProperty('--titlebar-font-size');
        } else if (!fontPixels) {
            checkDisplayScale();
        } else {
            // Cancel zoom immediately. Only check for a monitor change once
            // the viewport and overlay have both caught up with the new ratio.
            applyFontSize();
            displayCheck = setTimeout(checkDisplayScale, 150);
        }
    }

    sizeTitlebar();
    overlay.addEventListener('geometrychange', sizeTitlebar);
    window.addEventListener('resize', sizeTitlebar);
}

document.body.classList.remove('body-dummy');
globalThis.toggleTheme = () => {
    theme.bsTheme = theme.bsTheme === 'dark' ? 'light' : 'dark';
};

function showStartupError(message) {
    const startup = document.getElementById('startup');
    if (!startup) return;

    const alert = document.getElementById('startup-error');
    alert.querySelector('[data-startup-description]').textContent = message;
    document.getElementById('startup-loading').hidden = true;
    startup.setAttribute('aria-busy', 'false');
    startup.setAttribute('aria-label', 'PDFtoImage startup');
    alert.hidden = false;
}

async function supportsWasmExceptions() {
    // A module with a try_table and a catch_ref target of type exnref.
    const probe = new Uint8Array([
        0, 97, 115, 109, 1, 0, 0, 0,
        1, 4, 1, 96, 0, 0, 3, 2, 1, 0, 13, 3, 1, 0, 0,
        10, 18, 1, 16, 0, 2, 105, 31, 64, 1, 1, 0, 0, 8, 0, 11, 0, 11, 26, 11
    ]);
    try {
        await WebAssembly.compile(probe);
        return true;
    } catch {
        return false;
    }
}

async function startApp() {
    if (!await supportsWasmExceptions()) {
        showStartupError('This browser session does not support the WebAssembly features required by PDFtoImage. Open the app in a supported browser or browser profile.');
        return;
    }

    try {
        await Blazor.start({
            loadBootResource(type, name) {
                // The SDK emits the fingerprinted dotnet.js URL in the preload link.
                if (type === 'dotnetjs' && name === 'dotnet.js')
                    return document.querySelector('link[rel="preload"][as="script"][href^="_framework/dotnet."]').href;
                return null;
            }
        });
    } catch (error) {
        console.error('PDFtoImage could not start.', error);
        showStartupError('Reload the page and check your connection.');
    }
}

void startApp();

if ('serviceWorker' in navigator) {
    try {
        await navigator.serviceWorker.register('service-worker.js', { updateViaCache: 'none' });
    } catch (error) {
        console.warn('Offline conversion unavailable.', error);
    }
}
