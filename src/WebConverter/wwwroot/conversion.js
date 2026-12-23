let controller;
let root;
let incoming;
let image;
let imageUrl;
let imageVersion = 0;

// The browser can deliver a file before Blazor has attached the input.
function acceptFile(file) {
    incoming = file;
    if (!root && globalThis.Blazor?.navigateTo && location.pathname !== new URL(document.baseURI).pathname)
        Blazor.navigateTo(document.baseURI);
    deliverFile();
}

function deliverFile() {
    const input = root?.querySelector('#fileUpload');
    if (!incoming || !input) return;
    const transfer = new DataTransfer();
    transfer.items.add(incoming);
    incoming = null;
    input.files = transfer.files;
    input.dispatchEvent(new Event('change', { bubbles: true }));
}

globalThis.launchQueue?.setConsumer(async ({ files }) => {
    if (files.length) acceptFile(await files[0].getFile());
});

if ('serviceWorker' in navigator) {
    const share = new URL(location.href).searchParams.get('shared');
    navigator.serviceWorker.addEventListener('message', ({ data }) => {
        if (data.type === 'shared-pdf' && data.id === share) {
            history.replaceState(history.state, '', document.baseURI);
            if (data.file) acceptFile(data.file);
        }
        if (data.type === 'offline-ready' && root)
            root.querySelector('[data-offline]').hidden = false;
    });
    if (share) {
        try {
            // The share target's worker is already active when it redirects to this URL.
            const registration = await navigator.serviceWorker.getRegistration();
            registration?.active?.postMessage({ type: 'receive-webshare', id: share });
        } catch (error) {
            console.warn('Could not receive the shared PDF.', error);
        }
    }
}

export function connect(host) {
    root = host;
    controller = new AbortController();
    const { signal } = controller;

    if ('serviceWorker' in navigator)
        navigator.serviceWorker.ready
            .then(registration => {
                if (!signal.aborted) registration.active?.postMessage({ type: 'check-offline' });
            })
            .catch(error => console.warn('Could not check offline availability.', error));

    setupHelp(host, signal);
    host.addEventListener('invalid', event => {
        const panel = event.target.closest('details');
        if (panel) panel.open = true;
    }, { capture: true, signal });
    deliverFile();
}

export function disconnect() {
    controller?.abort();
    root = null;
    clearImage();
}

export function showInvalidField(host) {
    const invalid = host.querySelector('.invalid');
    if (!invalid) return;
    const panel = invalid.closest('details');
    if (panel) panel.open = true;
    invalid.focus();
}

function setupHelp(host, signal) {
    let button;
    let tip;
    let pinned = false;

    function hide() {
        if (!button) return;
        button.setAttribute('aria-expanded', 'false');
        tip.hidden = true;
        button = tip = null;
        pinned = false;
    }

    function position() {
        if (!button) return;
        const rect = button.getBoundingClientRect();
        if (!rect.height || rect.bottom < 0 || rect.top > innerHeight) return hide();
        const left = rect.left + (rect.width - tip.offsetWidth) / 2;
        tip.style.left = Math.max(8, Math.min(left, innerWidth - tip.offsetWidth - 8)) + 'px';
        const top = rect.top - tip.offsetHeight;
        tip.style.top = (top < 8 ? rect.bottom : top) + 'px';
    }

    function show(target) {
        if (target !== button) hide();
        button = target;
        tip = button.nextElementSibling;
        tip.hidden = false;
        button.setAttribute('aria-expanded', 'true');
        position();
    }

    host.addEventListener('pointerover', event => {
        const target = event.target.closest('.help-button');
        if (target && event.pointerType === 'mouse' && !pinned) show(target);
    }, { signal });
    host.addEventListener('pointerout', event => {
        if (button && !pinned && !button.parentElement.contains(event.relatedTarget)) hide();
    }, { signal });
    host.addEventListener('click', event => {
        const target = event.target.closest('.help-button');
        if (!target) return;
        if (target === button && pinned) return hide();
        if (event.detail === 0)
            target.scrollIntoView({ block: 'nearest', behavior: 'instant' });
        show(target);
        pinned = true;
    }, { signal });
    function dismissOutside(event) {
        if (button && !button.parentElement.contains(event.target)) hide();
    }
    document.addEventListener('pointerdown', dismissOutside, { signal });
    document.addEventListener('focusin', dismissOutside, { signal });
    document.addEventListener('keydown', event => {
        if (event.key === 'Escape') hide();
    }, { signal });
    window.addEventListener('resize', position, { signal });
    window.addEventListener('scroll', position, { signal, capture: true });
}

export function nextPaint() {
    return new Promise(resolve => {
        if (document.hidden) return resolve();
        requestAnimationFrame(() => setTimeout(resolve, 0));
    });
}

export function clearImage() {
    ++imageVersion;
    if (imageUrl) URL.revokeObjectURL(imageUrl);
    image = imageUrl = null;
}

export async function setImage(stream, name, type) {
    const version = imageVersion;
    const bytes = await stream.arrayBuffer();
    if (version !== imageVersion) return null;
    image = new File([bytes], name, { type });
    imageUrl = URL.createObjectURL(image);
    return imageUrl;
}

export function canShare() {
    return navigator.canShare?.({ files: [image] }) ?? false;
}

export async function share() {
    try {
        await navigator.share({ files: [image] });
    } catch (error) {
        if (error.name !== 'AbortError') throw error;
    }
}

export async function reveal(preview, title) {
    const img = preview.querySelector('img');
    try {
        await img.decode();
    } catch (error) {
        if (img.isConnected && img.src === imageUrl) throw error;
        return;
    }
    if (!img.isConnected || img.src !== imageUrl) return;

    const settings = root.querySelector('.settings');
    const rect = preview.getBoundingClientRect();
    const stacked = rect.top >= settings.getBoundingClientRect().bottom;
    const scroll = rect.bottom < 0 || (stacked && (rect.top < 0 || rect.bottom > innerHeight));
    if (scroll || document.activeElement === document.body)
        title.focus({ preventScroll: true });
    if (scroll) {
        preview.scrollIntoView({
            block: 'start',
            behavior: matchMedia('(prefers-reduced-motion: reduce)').matches ? 'instant' : 'smooth'
        });
    }
}
