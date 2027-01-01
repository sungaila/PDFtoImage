import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';

const script = fileURLToPath(new URL('./publish.mjs', import.meta.url));

function archive(t, kind) {
    const cwd = mkdtempSync(join(tmpdir(), 'pdftoimage-'));
    t.after(() => rmSync(cwd, { recursive: true, force: true }));
    mkdirSync(join(cwd, 'reports'));
    execFileSync(process.execPath, [script, kind, 'init'], { cwd });
    const read = file => readFileSync(join(cwd, 'history', file), 'utf8');
    function publish(id, attempt, rows, publication = 'regular') {
        for (const platform of ['Win32', 'Linux', 'macOS']) {
            const report = { platform, arch: 'x64', finished: true, errors: [], rows };
            writeFileSync(join(cwd, 'reports', platform + '.json'), JSON.stringify(report));
        }
        execFileSync(process.execPath, [script, kind], {
            cwd, env: { ...process.env, GITHUB_RUN_ID: id, GITHUB_RUN_ATTEMPT: attempt, GITHUB_OUTPUT: '',
                MONITOR_PUBLICATION: publication }
        });
        return JSON.parse(read('index.json'));
    }
    return { publish, read };
}

test('only successful release comparisons advance each runtime baseline', t => {
    const { publish, read } = archive(t, 'benchmark');
    const release = (tfm, Core) => ({ label: 'release', runtime: { tfm }, versions: { Core } });
    publish(9, 1, [release('net11.0', 'old')]);
    const index = publish(10, 1, [
        release('net11.0', 'new'), { runtime: { tfm: 'net11.0' }, label: 'previous', error: 'failed' },
        release('net481', 'new'), { runtime: { tfm: 'net481' }, label: 'master', error: 'failed' }
    ]);
    assert.deepEqual(index.baselines.Win32, { 'net11.0': { Core: 'old' }, net481: { Core: 'new' } });
    const badge = read('status.svg');
    const retry = publish(9, 2, [release('net481', 'old')]);
    assert.deepEqual(retry.baselines, index.baselines);
    assert.deepEqual(retry.runs.map(r => r.id), ['10-1', '9-2', '9-1']);
    assert.equal(read('status.svg'), badge);
});

test('older retries preserve the Canary cache and badge, current retries update both', t => {
    const { publish, read } = archive(t, 'canary');
    const row = status => ({ key: 'test', complete: true, status });
    publish(10, 1, [row('green')]);
    const badge = read('status.svg');
    publish(9, 2, [row('red')]);
    assert.equal(JSON.parse(read('runs/9-2.json')).status, 'red');
    assert.equal(JSON.parse(read('tested.json')).test.status, 'green');
    assert.equal(read('status.svg'), badge);
    publish(10, 2, [row('yellow')]);
    assert.equal(JSON.parse(read('tested.json')).test.status, 'yellow');
    assert.notEqual(read('status.svg'), badge);
});

test('a published comparison is excluded from regular status and both baseline indexes', t => {
    const { publish, read } = archive(t, 'benchmark');
    const master = sha => ({ label: 'master', sha, runtime: { tfm: 'net11.0' } });
    const release = Core => ({ label: 'release', runtime: { tfm: 'net11.0' }, versions: { Core } });
    publish(12, 1, [{ ...release('comparison'), label: 'candidate' }], 'comparison');
    assert.equal(JSON.parse(read('overview.json')).date, undefined);
    assert.equal(JSON.parse(read('runs/12-1.json')).type, 'comparison');
    const first = publish(10, 1, [master('before'), release('old')]);
    const baseline = read('overview.json');
    const badge = read('status.svg');
    const comparison = publish(12, 2, [{ ...release('comparison'), label: 'comparison', error: 'failed' }], 'comparison');
    assert.deepEqual(comparison.baselines, first.baselines);
    assert.deepEqual(first.masterBaselines.Win32.x64['net11.0'], { sha: 'before', run: '10-1' });
    assert.deepEqual(comparison.masterBaselines, first.masterBaselines);
    assert.equal(read('overview.json'), baseline);
    assert.equal(read('status.svg'), badge);

    const retried = publish(10, 2, [master('before'), release('new')]);
    assert.deepEqual(retried.runs.map(r => [r.id, r.type]), [
        ['12-2', 'comparison'], ['12-1', 'comparison'], ['10-2', undefined], ['10-1', undefined]
    ]);
    assert.equal(retried.baselines.Win32['net11.0'].Core, 'new');
    assert.equal(retried.masterBaselines.Win32.x64['net11.0'].run, '10-2');
    assert.equal(JSON.parse(read('overview.json')).date, retried.runs[2].date);
});
