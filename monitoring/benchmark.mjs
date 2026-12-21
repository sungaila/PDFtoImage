import { join, resolve } from 'node:path';
import { available, build, execute, hash, index, plan, platform, report, runtimeList, save } from './common.mjs';

const fixture = resolve('src/Tests/Assets/Wikimedia_Commons_web.pdf');
const repetitions = 5;
report.suite = 1;
report.fixture = hash(fixture);
report.revision = process.env.GITHUB_SHA ?? execute('git', ['rev-parse', 'HEAD']);

function combinations(current, previous) {
    const variants = { release: current, master: { ...current, Source: 'master' } };
    if (!previous) return variants;
    const changed = key => current[key] !== previous[key];
    if (!Object.keys(current).some(changed)) return variants;
    variants.previous = previous;
    // Test both native updates independently on the old package, then move
    // the core forward before Parallel (which may require the new core).
    const native = ['Pdfium', 'Skia'].filter(changed);
    if (native.length === 2) {
        variants.Pdfium = { ...previous, Pdfium: current.Pdfium };
        variants.Skia = { ...previous, Skia: current.Skia };
    }
    if (native.length && (changed('Core') || changed('Parallel')))
        variants.dependencies = { ...previous, Pdfium: current.Pdfium, Skia: current.Skia };
    if (changed('Core') && changed('Parallel'))
        variants.Core = { ...current, Parallel: previous.Parallel };
    return variants;
}

function benchmarkScenarios(row) {
    const scenarios = ['pages', 'jpeg'];
    const { Parallel } = row.versions;
    if (!Parallel) return scenarios;
    scenarios.push('cold');
    if (row.label === 'master' || Number.parseInt(Parallel, 10) >= 2) scenarios.push('warm');
    else row.unavailable = 'WarmupAsync requires PDFtoImage.Parallel 2 or later';
    return scenarios;
}

function prepare(runtime) {
    const current = {
        Core: available(plan.versions.PDFtoImage),
        Skia: available(plan.versions.SkiaSharp),
        Pdfium: available(plan.versions['bblanchon.PDFium.' + platform])
    };
    if (runtime.patch) current.Parallel = available(plan.versions['PDFtoImage.Parallel']);
    const sourceParallel = runtime.patch ? 'source' : undefined;
    const previous = index.baselines?.[platform]?.[runtime.tfm];
    const jobs = [];
    for (const [label, versions] of Object.entries(combinations(current, previous))) {
        const row = { label, versions, runtime, measurements: {} };
        report.rows.push(row);
        try {
            const requested = label === 'master' ? { ...versions, Core: undefined, Parallel: sourceParallel } : versions;
            const { cwd, graph, resolved } = build('Benchmark', runtime, requested);
            row.graph = graph;
            row.versions = resolved;
            for (const scenario of benchmarkScenarios(row)) {
                const metric = { samples: [] };
                row.measurements[scenario] = metric;
                jobs.push({ scenario, cwd, metric, runtime });
            }
        } catch (error) {
            row.error = error.message;
        }
    }
    return jobs;
}

function measure({ scenario, cwd, metric, runtime }) {
    if (metric.error) return;
    try {
        const exe = platform === 'Win32' ? 'Benchmark.exe' : 'Benchmark';
        const line = execute(join(cwd, exe), [fixture, scenario], cwd).split('\n').at(-1);
        const [tag, ms, warmup, version, pid] = line.split(' ');
        const duration = Number(ms);
        if (tag !== 'sample' || !Number.isFinite(duration) || duration <= 0 || (runtime.patch && version !== runtime.patch))
            throw new Error('Invalid sample or runtime: ' + line);
        metric.samples.push({ ms: duration, warmup: Number(warmup), version, pid });
    } catch (error) {
        metric.error = error.message;
    }
}

function median(values) {
    return values.sort((a, b) => a - b)[Math.floor(values.length / 2)];
}

function summarize(row) {
    for (const metric of Object.values(row.measurements)) {
        if (metric.samples.length !== repetitions) {
            row.error = metric.error ?? 'Incomplete measurement';
            continue;
        }
        const times = metric.samples.map(s => s.ms);
        metric.ms = median(times);
        metric.mad = median(times.map(t => Math.abs(t - metric.ms)));
        metric.warmup = median(metric.samples.map(s => s.warmup));
    }
    const { jpeg, cold, warm } = row.measurements;
    if (jpeg?.ms) {
        for (const metric of [cold, warm]) {
            if (metric?.ms) metric.speedup = jpeg.ms / metric.ms;
        }
    }
}

function component(name) {
    if (name.startsWith('SkiaSharp')) return 'Skia';
    if (name.startsWith('bblanchon.PDFium.')) return 'Pdfium';
    if (name === 'PDFtoImage') return 'Core';
    if (name === 'PDFtoImage.Parallel') return 'Parallel';
    return name;
}

// Attribute changes only when the rest of the resolved graph is identical.
function compare(row, reference) {
    if (!row.graph || !reference?.graph) return;
    const names = new Set([...Object.keys(row.graph), ...Object.keys(reference.graph)]);
    const changes = new Set([...names].filter(n => row.graph[n] !== reference.graph[n]).map(component));
    let change = 'Combined';
    if (row.label === 'master') change = 'Source';
    else if (changes.size === 1) [change] = changes;
    for (const [scenario, metric] of Object.entries(row.measurements)) {
        // A change to Parallel cannot explain a change in a serial workload.
        if (change === 'Parallel' && ['pages', 'jpeg'].includes(scenario)) continue;
        const baseline = reference.measurements[scenario];
        if (!metric.ms || !baseline?.ms) continue;
        metric.delta = (metric.ms / baseline.ms - 1) * 100;
        metric.reference = reference.label;
        metric.change = change;
        const noise = Math.max(0.05 * baseline.ms, 3 * (metric.mad + baseline.mad));
        const direction = metric.delta > 0 ? 'slower' : 'faster';
        metric.trend = Math.abs(metric.ms - baseline.ms) <= noise ? 'within noise' : direction;
    }
}

for (const runtime of runtimeList) {
    try {
        const jobs = prepare(runtime);
        for (let i = 0; i < repetitions; i++) {
            // Alternate ordering to reduce bias from runner load and filesystem caches.
            if (i) jobs.reverse();
            for (const job of jobs) measure(job);
        }
        const rows = report.rows.filter(r => r.runtime === runtime);
        for (const row of rows) summarize(row);
        const previous = rows.find(r => r.label === 'previous');
        const release = rows.find(r => r.label === 'release');
        const dependencies = rows.find(r => r.label === 'dependencies') ?? previous;
        const core = rows.find(r => r.label === 'Core') ?? dependencies;
        for (const row of rows) {
            let reference = previous;
            if (row.label === 'Core') reference = dependencies;
            if (row.label === 'release') reference = core;
            if (row.label === 'master') reference = release;
            if (row !== previous) compare(row, reference?.error && row.label !== 'master' ? previous : reference);
            if (row === release && core && core !== dependencies) {
                // Compare serial workloads against the last variant before the core update.
                const { pages, jpeg } = row.measurements;
                if (pages && jpeg) compare({ ...row, measurements: { pages, jpeg } }, dependencies);
            }
            console.log(runtime.tfm, row.label, row.error ?? row.measurements.jpeg?.ms);
        }
    } catch (error) {
        report.errors.push(runtime.tfm + ': ' + error.message);
    }
    save();
}
save(true);
