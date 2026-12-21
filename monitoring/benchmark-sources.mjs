import { existsSync, mkdtempSync, readFileSync, rmSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { execute } from './common.mjs';

const sources = new Map();

// Keep the benchmark harness, fixtures and SDK from the current checkout.
// The Actions checkout is shallow. Fetch only the requested commit on a cache miss.
export function previousSource(sha) {
    if (!/^[0-9a-f]{40}$/.test(sha)) throw new Error('Invalid baseline commit');
    if (sources.has(sha)) return sources.get(sha);
    if (execute('git', ['rev-parse', '--is-shallow-repository']) === 'true')
        execute('git', ['fetch', '--depth=1', '--no-tags', 'origin', sha]);

    const root = mkdtempSync(resolve('monitoring/obj/source-' + sha.slice(0, 8) + '-'));
    const archive = join(root, 'libraries.tar');
    try {
        execute('git', ['archive', '--format=tar', '--output=' + archive, sha, '--',
            'src/PDFtoImage', 'src/Parallel', 'src/Directory.Packages.props']);
        execute('tar', ['-xf', 'libraries.tar'], root);
    } finally {
        rmSync(archive, { force: true });
    }
    sources.set(sha, root);
    return root;
}

export function legacyParallel(root) {
    const api = ['Shipped', 'Unshipped'].map(name => join(root, 'src/Parallel/PublicAPI.' + name + '.txt'))
        .filter(existsSync).map(file => readFileSync(file, 'utf8')).join('\n');
    return !api.includes('ParallelPdfProcessor.EncodeAsync(');
}
