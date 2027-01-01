const keys = ['run', 'runner', 'runtime', 'scenario', 'dpi'];

export function reportRoute(kind, address, base) {
    const url = new URL(address, base);
    const run = url.pathname === new URL(kind + '/run', base).pathname;
    const selection = {};
    if (run) {
        for (const key of kind === 'canary' ? keys.slice(0, 2) : keys) {
            const value = url.searchParams.get(key);
            if (value) selection[key] = value;
        }
    }
    return { run, selection };
}

export function reportPath(kind, selection) {
    if (!selection) return kind;
    const search = new URLSearchParams();
    for (const key of kind === 'canary' ? keys.slice(0, 2) : keys)
        if (selection[key]) search.set(key, selection[key]);
    return kind + '/run' + (search.size ? '?' + search : '');
}

export const validRunId = id => typeof id === 'string' && /^\d+-\d+$/.test(id);
