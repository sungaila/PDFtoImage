import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { isDeepStrictEqual } from 'node:util';

const compareVersion = new Intl.Collator('en', { numeric: true }).compare;
const statuses = ['green', 'yellow', 'red'];
const scenarios = {
    jpeg: ['jpeg', 'cold', 'warm'],
    encoding: ['encoding-async-jpeg', 'encoding-async-png', 'encoding-async-webp']
};

function readRun(directory, id) {
    try {
        return JSON.parse(readFileSync(join(directory, 'runs', id + '.json'), 'utf8'));
    } catch (error) {
        if (error.code === 'ENOENT' || error instanceof SyntaxError) return null;
        throw error;
    }
}

// The index is newest first, including retries. Keep only the small contributions
// to the overview in memory, not the package graphs and individual test failures.
function* reports(directory, runs) {
    const seen = new Set();
    for (const { id } of runs) {
        if (!/^\d+-\d+$/.test(id) || seen.has(id)) continue;
        seen.add(id);
        const run = readRun(directory, id);
        if (run?.id !== id || !Array.isArray(run.reports) || typeof run.date !== 'string' || !Number.isFinite(Date.parse(run.date))) continue;
        for (const report of run.reports) {
            if (report?.arch && ['Win32', 'Linux', 'macOS'].includes(report.platform) && Array.isArray(report.rows))
                yield { report, date: run.date };
        }
    }
}

function validVersions(v) {
    const packages = [v?.Core, v?.Skia, v?.Pdfium];
    if (v?.Parallel != null) packages.push(v.Parallel);
    return packages.every(x => typeof x === 'string' && /^\d+(\.\d+)*([+-][\w.+-]+)?$/.test(x));
}

function defaults(row) {
    return Array.isArray(row.variants) && (row.variants.includes('Package defaults') || row.variants.includes('Control'));
}

function samePackages(a, b) {
    return a.Core === b.Core && a.Parallel === b.Parallel;
}

function recordTest(tests, report, row) {
    const { Core, Parallel, Pdfium, Skia } = row.versions;
    const key = [Core, Parallel, Pdfium, Skia, report.platform, report.arch, row.runtime.tfm].join('/');
    const tested = Date.parse(row.tested);
    // Reuse retains the original timestamp. A later publication is not a retest.
    if (tested <= (tests.get(key)?.tested ?? -Infinity)) return;
    tests.set(key, { tested, versions: row.versions, status: row.complete === false ? 'red' : row.status });
}

function canaryTable(tests, packages, dependency) {
    const other = dependency === 'Pdfium' ? 'Skia' : 'Pdfium';
    const pinned = packages[dependency];
    const rows = new Map([[pinned, { version: pinned }]]);
    for (const { versions, status } of tests.values()) {
        const version = versions[dependency];
        if (versions[other] !== packages[other] || compareVersion(version, pinned) < 0) continue;
        if (versions.Parallel && versions.Parallel !== packages.Parallel) continue;
        const column = versions.Parallel ? 'parallel' : 'core';
        const row = rows.get(version) ?? { version };
        if (statuses.indexOf(status) > statuses.indexOf(row[column])) row[column] = status;
        rows.set(version, row);
    }
    return [...rows.values()].sort((a, b) => compareVersion(b.version, a.version));
}

function collectTests(tests, report, rows, controls, packages) {
    for (const row of rows) {
        const v = row.versions;
        if (v.Core !== packages.Core) continue;
        const control = controls.find(c => c.runtime.tfm === row.runtime.tfm && samePackages(c.versions, v));
        if (!control || control.versions.Pdfium !== packages.Pdfium || control.versions.Skia !== packages.Skia) continue;
        packages.Parallel ??= v.Parallel;
        recordTest(tests, report, row);
    }
}

function canaryOverview(history) {
    const tests = new Map();
    let packages;
    for (const { report } of history) {
        const rows = report.rows.filter(row => validVersions(row?.versions) && row.runtime?.tfm &&
            statuses.includes(row.status) && Number.isFinite(Date.parse(row.tested)));
        const controls = rows.filter(defaults);
        const core = controls.find(row => !row.versions.Parallel) ?? controls[0];
        if (!packages && core) packages = { ...core.versions };
        if (packages) collectTests(tests, report, rows, controls, packages);
    }
    if (!packages) return {};
    return { packages, pdfium: canaryTable(tests, packages, 'Pdfium'), skia: canaryTable(tests, packages, 'Skia') };
}

function median(values) {
    if (!values.length) return null;
    values.sort((a, b) => a - b);
    const mid = Math.floor(values.length / 2);
    return values.length % 2 ? values[mid] : (values[mid - 1] + values[mid]) / 2;
}

function measurements(report, row) {
    if (!row.sameAs) return row.measurements;
    // A default restore can share a build with any identical NuGet variant,
    // but never with a source build or a different runtime.
    const match = report.rows.find(r => r?.label === row.sameAs && r.label !== 'master' && !r.sha && !r.skipped &&
        r.runtime?.tfm === row.runtime.tfm && isDeepStrictEqual(row.versions, r.versions) &&
        isDeepStrictEqual(row.graph, r.graph));
    return match?.measurements;
}

function sample(metric, values) {
    if (!metric) return;
    if (!metric.error && Number.isFinite(metric.ms) && metric.ms >= 0) values.times.push(metric.ms);
    const memory = metric.memory;
    if (!metric.memoryError && Number.isFinite(memory?.peakBytes) && memory.peakBytes > 0) {
        values.peaks.push(memory.peakBytes);
        if (memory.limitedCoverage) values.limitedCoverage = true;
    }
}

function summary(values) {
    return {
        ms: median(values.times), timeRuns: values.times.length,
        peakBytes: median(values.peaks), memoryRuns: values.peaks.length,
        limitedCoverage: values.limitedCoverage
    };
}

function scenarioKey(report, modes) {
    // All scenario fields (including the fixture and warmup policy) affect comparability.
    return modes.map(mode => {
        const scenario = report.scenarios?.[mode];
        if (!scenario) return null;
        return Object.keys(scenario)
            .sort((a, b) => a.localeCompare(b, 'en'))
            .map(key => [key, scenario[key]]);
    });
}

function serialKey({ Core, Skia, Pdfium }) {
    return [Core, Skia, Pdfium].join('/');
}

function addBuild(series, row, metrics, modes, date) {
    const { Core, Parallel, Skia, Pdfium } = row.versions;
    const source = row.label === 'master';
    const key = JSON.stringify([source ? row.sha : Core, source ? null : Parallel, Skia, Pdfium]);
    const builds = source ? series.master : series.release;
    const point = builds.get(key) ?? { versions: row.versions, sha: row.sha, date, measurements: {} };
    if (date < point.date) point.date = date;
    builds.set(key, point);
    for (const mode of modes) {
        if (mode !== 'jpeg' && !Parallel) continue;
        if (!source && mode === 'jpeg') {
            const id = serialKey(row.versions);
            if (!series.serial.has(id)) series.serial.set(id, { times: [], peaks: [] });
            sample(metrics[mode], series.serial.get(id));
        } else {
            point.measurements[mode] ??= { times: [], peaks: [] };
            sample(metrics[mode], point.measurements[mode]);
        }
    }
}

function addRow(groups, report, row, date) {
    const tfm = row.runtime?.tfm;
    if (!/^net\d+\.\d+$/.test(tfm) || !validVersions(row.versions) || row.skipped) return;
    const metrics = measurements(report, row);
    if (!metrics) return;
    const { platform, arch } = report;
    for (const [group, modes] of Object.entries(scenarios)) {
        if (!modes.some(mode => metrics[mode])) continue;
        const signature = scenarioKey(report, modes);
        if (!signature.some(Boolean)) continue;
        const key = JSON.stringify([platform, arch, tfm, group, signature]);
        if (!groups.has(key)) groups.set(key, {
            platform, arch, tfm, group, release: new Map(), master: new Map(), serial: new Map()
        });
        addBuild(groups.get(key), row, metrics, modes, date);
    }
}

function points(builds, serial) {
    const ordered = [...builds.values()];
    if (serial) {
        ordered.sort((a, b) => compareVersion(a.versions.Core, b.versions.Core) ||
            compareVersion(a.versions.Parallel ?? '', b.versions.Parallel ?? ''));
        // A Parallel-only update must not duplicate the serial point for the same Core release.
        for (const point of ordered) {
            const id = serialKey(point.versions);
            if (serial.has(id)) point.measurements.jpeg = serial.get(id);
            serial.delete(id);
        }
    } else {
        ordered.sort((a, b) => a.date.localeCompare(b.date));
    }
    return ordered.map(point => {
        const metrics = Object.entries(point.measurements).filter(([, m]) => m.times.length || m.peaks.length);
        return { ...point, measurements: Object.fromEntries(metrics.map(([key, m]) => [key, summary(m)])) };
    });
}

function benchmarkOverview(history) {
    const groups = new Map();
    for (const { report, date } of history) {
        for (const row of report.rows) {
            if (row?.label === 'master' && typeof row.sha === 'string' && row.sha) addRow(groups, report, row, date);
        }
        if (!Array.isArray(report.archiveRows)) continue;
        for (const row of report.archiveRows) {
            if (row?.label === 'release-default') addRow(groups, report, row, date);
        }
    }
    const series = [];
    for (const { platform, arch, tfm, group, release, master, serial } of groups.values()) {
        series.push({
            platform, arch, tfm, group,
            release: points(release, serial), master: points(master)
        });
    }
    return { series };
}

export function overview(directory, { kind, runs }) {
    const history = reports(directory, runs);
    const data = kind === 'canary' ? canaryOverview(history) : benchmarkOverview(history);
    return { schema: 1, kind, date: runs[0]?.date, ...data };
}
