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
    function publish(id, attempt, rows) {
        for (const platform of ['Win32', 'Linux', 'macOS']) {
            const report = { platform, finished: true, errors: [], rows };
            writeFileSync(join(cwd, 'reports', platform + '.json'), JSON.stringify(report));
        }
        execFileSync(process.execPath, [script, kind], {
            cwd, env: { ...process.env, GITHUB_RUN_ID: id, GITHUB_RUN_ATTEMPT: attempt, GITHUB_OUTPUT: '' }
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
