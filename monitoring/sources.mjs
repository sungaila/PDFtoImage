import { spawnSync } from 'node:child_process';
import { existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { execute } from './common.mjs';

const sources = new Map();

// Keep the harness and SDK from the workflow checkout. Extract all tracked files
// so the selected revision can use its own relative project imports.
export function sourceRoot(sha, full = true) {
    if (!/^[0-9a-f]{40}$/.test(sha)) throw new Error('Invalid source commit');
    const key = sha + '/' + full;
    if (sources.has(key)) return sources.get(key);
    if (spawnSync('git', ['cat-file', '-e', sha + '^{commit}'], { stdio: 'ignore' }).status !== 0)
        execute('git', ['fetch', '--depth=1', '--no-tags', 'origin', sha]);

    const scratch = resolve('monitoring/obj');
    mkdirSync(scratch, { recursive: true });
    const root = mkdtempSync(join(scratch, 'source-' + sha.slice(0, 8) + '-'));
    const archive = join(root, 'libraries.tar');
    try {
        const paths = full ? [] : ['--', 'src/PDFtoImage', 'src/Parallel', 'src/Directory.Packages.props'];
        execute('git', ['archive', '--format=tar', '--output=' + archive, sha, ...paths]);
        execute('tar', ['-xf', 'libraries.tar'], root);
    } finally {
        rmSync(archive, { force: true });
    }
    sources.set(key, root);
    return root;
}

export function hasParallel(root) {
    return existsSync(join(root, 'src/Parallel/Parallel.csproj'));
}

export function legacyParallel(root) {
    const api = ['Shipped', 'Unshipped'].map(name => join(root, 'src/Parallel/PublicAPI.' + name + '.txt'))
        .filter(existsSync).map(file => readFileSync(file, 'utf8')).join('\n');
    return !api.includes('ParallelPdfProcessor.EncodeAsync(');
}
