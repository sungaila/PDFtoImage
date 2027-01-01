import assert from 'node:assert/strict';
import { test } from 'node:test';
import { reportPath, reportRoute, validRunId } from '../src/WebConverter/wwwroot/report-route.mjs';

const base = 'https://www.sungaila.de/PDFtoImage/';

test('Benchmark run URL round-trips the specific attempt, runner, runtime and DPI filter', () => {
    const selection = { run: '52319334171-2', runner: 'Win32', runtime: 'net11.0', scenario: 'tiling-dpi', dpi: '600' };
    const path = reportPath('benchmark', selection);
    assert.deepEqual(reportRoute('benchmark', path, base), { run: true, selection });
    assert.equal(new URL(path, base).pathname, '/PDFtoImage/benchmark/run');
    assert.equal(validRunId(selection.run), true);
    for (const invalid of ['52319334171', '../52319334171-2', '1-1.json', '', null])
        assert.equal(validRunId(invalid), false);
});

test('Canary retains the runner and attempt and both base routes select Overview', () => {
    const selection = { run: '14-1', runner: 'Linux', runtime: 'net11.0' };
    assert.deepEqual(reportRoute('canary', reportPath('canary', selection), base),
        { run: true, selection: { run: '14-1', runner: 'Linux' } });
    for (const kind of ['canary', 'benchmark'])
        assert.deepEqual(reportRoute(kind, reportPath(kind), base), { run: false, selection: {} });
});
