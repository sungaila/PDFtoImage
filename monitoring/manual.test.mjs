import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { cacheKey, canReuse } from './canary-cache.mjs';

const script = fileURLToPath(new URL('./resolve.mjs', import.meta.url));
const sha = 'a'.repeat(40);
const mock = `globalThis.fetch = async url => {
    let response;
    const parsed = new URL(url);
    if (parsed.hostname === 'api.github.com') {
        if (!parsed.pathname.endsWith('/commits/tags%2Fv6.1.0')) throw new Error('Unexpected ref lookup');
        response = { sha: '${sha}' };
    } else if (parsed.hostname === 'builds.dotnet.microsoft.com') {
        response = { 'releases-index': [{ product: '.NET', 'support-phase': 'active', 'channel-version': '11.0',
            'latest-sdk': '11.0.101', 'latest-runtime': '11.0.1' }] };
    } else if (url.includes('/v3-flatcontainer/')) {
        response = { versions: ['4.159.0', '4.160.0-preview.1', '161.0.8218'] };
    } else {
        const version = url.includes('/skiasharp/') ? '4.159.0' : '6.1.0';
        response = { items: [{ items: [{ catalogEntry: { version, listed: true } }] }] };
    }
    return Response.json(response);
};`;

function resolve(t, kind, options = {}) {
    const cwd = mkdtempSync(join(tmpdir(), 'pdftoimage-manual-'));
    t.after(() => rmSync(cwd, { force: true, recursive: true }));
    const output = join(cwd, 'output');
    const result = spawnSync(process.execPath, ['--import', 'data:text/javascript,' + encodeURIComponent(mock), script, kind], {
        cwd, encoding: 'utf8',
        env: {
            ...process.env, GITHUB_REF: 'refs/heads/master', GITHUB_EVENT_NAME: 'workflow_dispatch', GITHUB_OUTPUT: output,
            MONITOR_PUBLISH: '', MONITOR_PUBLISH_COMPARISON: '', MONITOR_SKIA: '', MONITOR_PDFIUM: '', MONITOR_SOURCE: '', MONITOR_COMPARISON: '', ...options
        }
    });
    const data = JSON.parse(readFileSync(join(cwd, 'monitoring/obj/plan.json'), 'utf8'));
    const log = readFileSync(output, 'utf8');
    assert.match(log, new RegExp('^mode=' + data.mode + '$', 'm'));
    return [result.status, data, log.match(/^publication=(\w+)$/m)?.[1]];
}

test('manual overrides accept exact NuGet previews and resolve a tag to a fixed commit', t => {
    const [exit, plan] = resolve(t, 'canary', { MONITOR_SOURCE: 'v6.1.0', MONITOR_SKIA: '4.160.0-preview.1' });
    assert.equal(exit, 0);
    assert.deepEqual(plan.errors, {});
    assert.equal(plan.mode, 'artifact');
    assert.equal(plan.commits.source, sha);
    assert.equal(plan.versions.SkiaSharp, '4.160.0-preview.1');
    assert.equal(plan.versions['SkiaSharp.NativeAssets.macOS'], plan.versions.SkiaSharp);
    assert.equal(plan.versions['bblanchon.PDFium.macOS'], undefined);
});

test('benchmark manual settings resolve stable packages and reject publishing any override', t => {
    const [exit, artifact] = resolve(t, 'benchmark', { MONITOR_COMPARISON: 'v6.1.0' });
    assert.equal(exit, 0);
    assert.equal(artifact.mode, 'artifact');
    assert.equal(artifact.versions.PDFtoImage, '6.1.0');
    assert.equal(artifact.commits.comparison, sha);
    assert.equal(artifact.versions.SkiaSharp, '4.159.0');
    const [badExit, rejected] = resolve(t, 'benchmark', { MONITOR_COMPARISON: 'v6.1.0', MONITOR_PUBLISH: 'true' });
    assert.equal(badExit, 1);
    assert.equal(rejected.mode, 'artifact');
    assert.match(rejected.errors.inputs, /no version or source overrides/);
    const [archiveExit, published] = resolve(t, 'benchmark', { MONITOR_PUBLISH: 'true' });
    assert.equal(archiveExit, 0);
    assert.equal(published.mode, 'archive');
});

test('canary cache invalidates a changed runtime patch, Framework build or runner image', () => {
    const report = { platform: 'Win32', arch: 'x64', image: '20261213.340.1', imageOs: 'win25' };
    const runtime = { tfm: 'net11.0', patch: '11.0.1' };
    const versions = { Core: '6.1.0', Pdfium: '161.0.8218', Skia: '4.159.0' };
    const key = (runner, target) => cacheKey(runner, target, versions, 'suite');
    assert.match(key(report, runtime), /^Win32\/v2\//);
    assert.notEqual(key(report, runtime), key(report, { ...runtime, patch: '11.0.2' }));
    assert.notEqual(key(report, runtime), key({ ...report, image: '20261220.1.0' }, runtime));
    const framework = { tfm: 'net481', frameworkBuild: '.NET Framework 4.8.9366.0' };
    assert.notEqual(key(report, framework), key(report, { ...framework, frameworkBuild: '.NET Framework 4.8.10011.0' }));
    assert.equal(canReuse(report, framework), true);
    assert.equal(canReuse({ ...report, image: undefined }, runtime), false);
    assert.equal(canReuse(report, { tfm: 'net481' }), false);
});

test('comparison publication leaves the benchmark in selected measurement mode', t => {
    const reference = { MONITOR_COMPARISON: 'v6.1.0' };
    const [, privatePlan, privatePublication] = resolve(t, 'benchmark', reference);
    assert.equal(privatePublication, undefined);
    const options = { ...reference, MONITOR_PUBLISH_COMPARISON: 'true' };
    const [exit, publicPlan, publication] = resolve(t, 'benchmark', options);
    assert.equal(exit, 0);
    assert.deepEqual(publicPlan, privatePlan);
    assert.equal(publication, 'comparison');

    for (const invalid of [{ GITHUB_REF: 'refs/heads/example' }, { MONITOR_PUBLISH: 'true' },
        { MONITOR_COMPARISON: '' }, { GITHUB_EVENT_NAME: 'schedule' }]) {
        const [code, plan, target] = resolve(t, 'benchmark', { ...options, ...invalid });
        assert.equal(code, 1);
        assert.match(plan.errors.inputs, /requires (a manual Benchmark on master|master and no version or source overrides)/);
        assert.equal(target, undefined);
    }
    const [canary] = resolve(t, 'canary', { MONITOR_PUBLISH_COMPARISON: 'true' });
    assert.equal(canary, 1);
});
