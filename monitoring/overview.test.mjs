import assert from 'node:assert/strict';
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { overview } from './overview.mjs';

const versions = { Core: '6.1.0', Pdfium: '160.0', Skia: '4.9' };
const runtime = { tfm: 'net11.0' };

function archive(t, kind) {
    const directory = mkdtempSync(join(tmpdir(), 'pdftoimage-overview-'));
    t.after(() => rmSync(directory, { recursive: true, force: true }));
    mkdirSync(join(directory, 'runs'));
    const index = { kind, runs: [] };
    function add(...reports) {
        const id = (index.runs.length + 1) + '-1';
        const date = new Date(index.runs.length * 1000).toISOString();
        index.runs.unshift({ id, date });
        const run = { id, date, reports: reports.map(r => ({ platform: 'Win32', arch: 'x64', ...r })) };
        writeFileSync(join(directory, 'runs', id + '.json'), JSON.stringify(run));
    }
    return { add, index, directory, read: () => overview(directory, index) };
}

function check(overrides, status = 'green', day = 1, variants = ['Latest PDFium']) {
    return { versions: { ...versions, ...overrides }, variants, runtime, status,
        complete: true, tested: new Date(Date.UTC(2026, 0, day)).toISOString() };
}

test('Canary keeps isolated updates, package columns and the latest real test per environment', t => {
    const { add, read } = archive(t, 'canary');
    const control = check({}, 'green', 1, ['Package defaults', 'Latest SkiaSharp']);
    const parallel = { Parallel: '2.0.0' };
    const update = { Pdfium: '161.0' };
    const old = check(update);
    add({ rows: [control, old, check({ ...update, Skia: '4.10' }, 'red', 1, ['Latest PDFium and SkiaSharp'])] });
    add({ rows: [control, check(update, 'red', 2)] },
        { platform: 'Linux', rows: [control, check(update, 'yellow')] });
    add({ rows: [control, { ...old, reused: true }, check(parallel, 'green', 3, ['Control']),
        check({ ...parallel, ...update }, 'green', 3, ['A', 'C'])] });
    assert.deepEqual(read().pdfium[0], { version: '161.0', core: 'red', parallel: 'green' });
    assert.equal(read().skia.length, 1);
    add({ rows: [control, check(update, 'green', 4), check({ Skia: '4.10' }, 'green', 4, ['B'])] });
    assert.equal(read().pdfium[0].core, 'yellow');
    assert.deepEqual(read().skia[0], { version: '4.10', core: 'green' });
    add({ platform: 'Linux', rows: [control, check(update, 'green', 5)] });
    assert.equal(read().pdfium[0].core, 'green');
    add({ rows: [check({ Core: '6.2.0' }, 'green', 6, ['Package defaults'])] });
    assert.deepEqual(read().pdfium, [{ version: '160.0', core: 'green' }]);
});

function benchmark(ms, overrides = {}) {
    const row = { versions: { ...versions, Parallel: '2.0.0' }, runtime, measurements: {
        jpeg: { ms, memory: { peakBytes: ms * 100 } }, cold: { ms }
    }, ...overrides };
    return {
        scenarios: { jpeg: { version: 1, fixture: 'pdf' }, cold: { version: 1, fixture: 'pdf', warmup: false } },
        rows: [{ ...row, label: 'release' }, { ...row, label: 'master', sha: 'abc' }],
        archiveRows: [{ ...row, label: 'release-default', measurements: undefined, sameAs: 'release' },
            { ...row, label: 'master-previous', sha: 'def' }]
    };
}

test('Benchmark resolves matching defaults and aggregates time and RSS independently across the full index', t => {
    const { add, read, directory, index } = archive(t, 'benchmark');
    for (let i = 1; i <= 14; i++) add(benchmark(i));
    const last = benchmark(15);
    last.rows[0].measurements.jpeg.memory = { peakBytes: null, retainedBytes: 1234 };
    last.rows[0].measurements.jpeg.allocatedBytes = 4096;
    add(last);
    index.runs.push(index.runs[0], { id: '98-1' }, { id: '99-1' });
    writeFileSync(join(directory, 'runs', '99-1.json'), '{');
    const [set] = read().series;
    assert.equal(set.master.length, 1);
    assert.equal(set.master[0].date, index.runs[14].date);
    assert.equal(set.release.length, 1);
    const metric = set.release[0].measurements.jpeg;
    assert.deepEqual([metric.ms, metric.timeRuns, metric.peakBytes, metric.memoryRuns], [8, 15, 750, 14]);
    assert.deepEqual([metric.allocatedBytes, metric.allocatedRuns, metric.retainedBytes, metric.retainedRuns],
        [4096, 1, 1234, 1]);
});

test('Benchmark separates fixtures, runners, dependencies, commits and independent Parallel releases', t => {
    const { add, read } = archive(t, 'benchmark');
    const changed = benchmark(5);
    changed.scenarios.jpeg.fixture = 'different';
    add(changed, { ...benchmark(10), platform: 'macOS', arch: 'arm64' }, benchmark(20, { runtime: { tfm: 'net481' } }));
    const first = benchmark(30);
    first.rows[0].measurements.jpeg.memory.limitedCoverage = true;
    add(first);
    const next = benchmark(50, { versions: { ...versions, Parallel: '2.1.0' } });
    next.rows[1].versions = { ...next.rows[1].versions, Pdfium: '161.0' };
    add(next);
    const badReference = benchmark(900);
    badReference.archiveRows[0].sameAs = 'master';
    badReference.rows[1].sha = 'new';
    add(badReference);
    const { series } = read();
    assert.equal(series.length, 3);
    const [set] = series;
    assert.equal(set.master.length, 3);
    assert.equal(set.release.length, 2);
    assert.deepEqual(set.release.map(p => p.measurements.cold.ms), [30, 50]);
    assert.equal(set.release[0].measurements.jpeg.ms, 40);
    assert.equal(set.release[0].measurements.jpeg.limitedCoverage, true);
    assert.equal(set.release[1].measurements.jpeg, undefined);
});

test('Benchmark keeps real retests and limits grouped points while deduplicating reused runner reports', t => {
    const { add, read, index } = archive(t, 'benchmark');
    const first = { ...benchmark(100), runId: '81', attempt: '1' };
    add(first);
    add(first);
    add({ ...benchmark(200), runId: '82', attempt: '1' });
    const comparison = benchmark(999);
    add(comparison);
    index.runs[0].type = 'comparison';
    let series = read().series.find(s => s.group === 'jpeg');
    assert.equal(series.master[0].measurements.jpeg.timeRuns, 2);
    assert.equal(series.master[0].measurements.jpeg.ms, 150);
    assert.equal(read().date, index.runs[1].date);

    for (let i = 0; i < 51; i++) {
        const other = benchmark(300 + i);
        other.rows[1].sha = 'new' + i;
        add(other);
    }
    series = read().series.find(s => s.group === 'jpeg');
    assert.equal(series.master.length, 50);
    assert.equal(index.runs.length, 55);
});

test('Benchmark shows distinct DPI series for synchronous Core on .NET Framework', t => {
    const { add, read } = archive(t, 'benchmark');
    const change = benchmark(10, { runtime: { tfm: 'net481' }, versions: { ...versions, Parallel: undefined } });
    for (const dpi of [72, 600]) {
        for (const mode of ['off', 'on']) {
            const id = 'tiling-dpi-' + dpi + '-' + mode;
            change.scenarios[id] = { fixture: 'pdf', version: 1, group: 'tiling-dpi', dpi, parallel: false,
                label: 'Tiling ' + mode, groupLabel: 'Tiling by DPI', tiling: mode === 'on' };
            for (const row of change.rows) row.measurements[id] = { ms: dpi };
        }
    }
    add(change);
    const groups = read().series.filter(s => s.group === 'tiling-dpi');
    assert.deepEqual(groups.map(s => s.dpi), [72, 600]);
    assert.equal(groups[1].tfm, 'net481');
    assert.equal(groups[1].master[0].measurements['tiling-dpi-600-on'].ms, 600);
});
