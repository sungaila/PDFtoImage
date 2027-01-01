import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { existsSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';

test('a selected source can be prepared from a fresh checkout without a generated PDF', t => {
    const cwd = mkdtempSync(join(tmpdir(), 'pdftoimage-sources-'));
    t.after(() => rmSync(cwd, { force: true, recursive: true }));
    const git = (...args) => execFileSync('git', args, { cwd, encoding: 'utf8' }).trim();
    git('init', '--quiet');
    writeFileSync(join(cwd, 'file.txt'), 'fixture');
    git('add', 'file.txt');
    git('-c', 'user.name=Benchmark Test', '-c', 'user.email=test@example.com',
        '-c', 'commit.gpgsign=false', 'commit', '--quiet', '-m', 'Fixture');
    const hash = git('rev-parse', 'HEAD');
    const source = new URL('./sources.mjs', import.meta.url).href;
    assert.equal(existsSync(join(cwd, 'monitoring', 'obj')), false);
    const extracted = execFileSync(process.execPath, ['--input-type=module', '-e',
        `import { sourceRoot } from ${JSON.stringify(source)}; console.log(sourceRoot(${JSON.stringify(hash)}));`
    ], { cwd, encoding: 'utf8', env: { ...process.env, MONITOR_PLAN: '{"kind":"benchmark","mode":"artifact","errors":{},"runtimes":[]}' } }).trim();
    assert.equal(existsSync(join(extracted, 'file.txt')), true);
});
