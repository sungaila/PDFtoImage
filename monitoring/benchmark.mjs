import { isDeepStrictEqual } from 'node:util';
import { compareRuntime } from './benchmark-comparisons.mjs';
import { hasParallel, legacyParallel, sourceRoot } from './sources.mjs';
import { join, resolve } from 'node:path';
import { document, documentDpi, documentPageCount } from './benchmark-fixture.mjs';
import { createCases } from './benchmark-cases.mjs';
import { artifact, available, build, execute, hash, index, plan, platform, report, runtimeList, save } from './common.mjs';

const fixture = resolve('src/Tests/Assets/Wikimedia_Commons_web.pdf');
const repetitions = 5;
report.suite = 1;
report.fixture = hash(fixture);
const cases = createCases(hash, { wikimedia: fixture, mixed: document.pdf });
const documentHash = hash(document.pdf);
const documentScenario = { version: 1, fixture: documentHash, pages: documentPageCount };
const image = { version: 1, fixture: report.fixture, dpi: 144, width: 840, height: 1190 };
const jpeg = { ...image, pages: 20, quality: 85 };
const workerJpeg = { ...jpeg, encoding: 'EncodeAsync per page in workers', workers: 2, concurrency: 2 };
const singlePage = { ...image, pages: 1, pageIndex: 0, encoding: 'PDFtoImage.Parallel.EncodeAsync', workers: 1, warmup: true };
const encodingScenarios = {
    'encoding-async-jpeg': { ...singlePage, format: 'JPEG', quality: 85 },
    'encoding-async-png': { ...singlePage, format: 'PNG' },
    'encoding-async-webp': { ...singlePage, format: 'WebP', quality: 85 }
};
report.scenarios = {
    pages: { version: 1, fixture: report.fixture, pages: 20, queries: 50 },
    jpeg: { ...jpeg, encoding: 'ToImages and serial JPEG encoding in host' },
    cold: { ...workerJpeg, warmup: false },
    warm: { ...workerJpeg, warmup: true },
    ...encodingScenarios,
    sizes: { ...documentScenario, queries: 50 },
    'sizes-parallel': { ...documentScenario, queries: 50, workers: 1 },
    'render-async': { ...documentScenario, dpi: documentDpi },
    'render-async-cold': { ...documentScenario, dpi: documentDpi, workers: 2 },
    'render-async-warm': { ...documentScenario, dpi: documentDpi, workers: 2 },
    ...Object.fromEntries(Object.entries(cases).map(([id, entry]) => [id, entry.definition]))
};

const renderScenarios = ['render-async', 'render-async-cold', 'render-async-warm'];
report.archiveRows = [];
report.comparisons = [];
report.runId = process.env.GITHUB_RUN_ID;
report.attempt = process.env.GITHUB_RUN_ATTEMPT;
report.sdk = execute('dotnet', ['--version']);
report.method = {
    variants: {
        release: 'Stable packages with latest PDFium and SkiaSharp',
        master: 'Current source with latest PDFium and SkiaSharp',
        candidate: 'Selected source commit or stable NuGet packages with the resolved dependency versions',
        comparison: 'Optional comparison commit measured with the same dependencies as the candidate',
        'release-default': 'Stable packages with NuGet defaults. sameAs references an identical package graph in this runtime.',
        'master-previous': 'Last successful source revision remeasured with current harness and dependencies. baseline.run identifies its original selection.'
    },
    comparisons: 'Look up each label by tfm within rows or archiveRows of this report. All pairs use this job. A commit range does not isolate individual commits.',
    time: 'Median and median absolute deviation in ms per job (per query for metadata). Fresh process per sample. WarmupAsync excluded from warm timings.',
    speedup: 'Serial median divided by parallel median for the same workload. Values above 1 are faster.',
    delta: '100 * (candidateMs / referenceMs - 1). Positive means slower. Noise is max(10% of reference, 3 * sum of MADs).',
    memory: 'Sampled peak RSS in bytes, separate run including workers. Shared pages may count more than once. Short peaks may be missed. Fewer than three samples give limited coverage.'
};
report.revision = process.env.GITHUB_SHA ?? execute('git', ['rev-parse', 'HEAD']);

function combinations(current, previous) {
    const variants = { release: current, master: { Source: 'master' } };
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

function benchmarkScenarios(row, legacy) {
    const scenarios = ['pages', 'jpeg', 'sizes', ...Object.keys(cases).filter(id => !cases[id].definition.parallel)];
    if (row.runtime.patch) scenarios.push('render-async');
    const { Parallel } = row.versions;
    if (!Parallel) return scenarios;
    scenarios.push('render-async-cold');
    if (legacy) row.unavailable = 'EncodeAsync, WarmupAsync and GetPageSizesAsync require Parallel 2 or later';
    else scenarios.push('cold', 'warm', ...Object.keys(encodingScenarios), 'sizes-parallel', 'render-async-warm',
        ...Object.keys(cases).filter(id => cases[id].definition.parallel));
    return scenarios;
}

function sourceRequest(row, current) {
    const { Skia, Pdfium } = current;
    const Parallel = row.runtime.patch ? 'source' : undefined;
    if (row.label === 'master') {
        row.sha = report.revision;
        return { Skia, Pdfium, Parallel, Source: 'master' };
    }
    const baseline = index.masterBaselines?.[platform]?.[report.arch]?.[row.runtime.tfm];
    row.baseline = baseline;
    row.sha = baseline?.sha;
    if (!baseline || row.sha === report.revision) {
        row.skipped = baseline ? 'unchanged' : 'no-reference';
        return;
    }
    const SourceRoot = sourceRoot(row.sha, false);
    return { Skia, Pdfium, Parallel, Source: 'master', SourceRoot };
}

function selectedRequest(row, current, sha) {
    if (!sha) return { ...current };
    const { Skia, Pdfium } = current;
    const SourceRoot = sourceRoot(sha);
    const Parallel = row.runtime.patch && hasParallel(SourceRoot) ? 'source' : undefined;
    if (row.runtime.patch && !Parallel) row.unavailable = 'The selected revision has no PDFtoImage.Parallel project';
    return { Skia, Pdfium, Parallel, Source: 'master', SourceRoot };
}

function prepareVariant(row, requested, jobs, rows) {
    const { runtime } = row;
    const legacy = requested.SourceRoot ? runtime.patch && legacyParallel(requested.SourceRoot)
        : Number.parseInt(requested.Parallel, 10) < 2;
    if (legacy) requested.LegacyParallel = 'true';
    const { cwd, graph, resolved } = build('Benchmark', runtime, requested);
    row.graph = graph;
    row.versions = resolved;
    if (row.label === 'release-default') {
        const match = rows.find(r => r !== row && !r.sha && isDeepStrictEqual(graph, r.graph));
        if (match) {
            row.sameAs = match.label;
            row.measurements = match.measurements;
            return;
        }
    }
    for (const scenario of benchmarkScenarios(row, legacy)) {
        const metric = { samples: [] };
        row.measurements[scenario] = metric;
        jobs.push({ scenario, cwd, metric, runtime });
    }
}

function prepare(runtime) {
    const current = {
        Skia: available(plan.versions.SkiaSharp),
        Pdfium: available(plan.versions['bblanchon.PDFium.' + platform])
    };
    if (!plan.commits?.source) {
        current.Core = available(plan.versions.PDFtoImage);
        if (runtime.patch) current.Parallel = available(plan.versions['PDFtoImage.Parallel']);
    }
    if (artifact) return prepareSelected(runtime, current);
    const previous = index.baselines?.[platform]?.[runtime.tfm];
    const variants = combinations(current, previous);
    variants['release-default'] = { Core: current.Core, Parallel: current.Parallel };
    variants['master-previous'] = { Source: 'master' };
    const jobs = [];
    const rows = [];
    for (const [label, versions] of Object.entries(variants)) {
        const row = { label, versions, runtime, measurements: {} };
        rows.push(row);
        const archiveOnly = label === 'release-default' || label === 'master-previous';
        (archiveOnly ? report.archiveRows : report.rows).push(row);
        try {
            const requested = versions.Source ? sourceRequest(row, current) : { ...versions };
            if (requested) prepareVariant(row, requested, jobs, rows);
        } catch (error) {
            row.error = error.message;
        }
    }
    return { jobs, rows };
}

function prepareSelected(runtime, current) {
    const jobs = [];
    const rows = [];
    const candidates = { candidate: plan.commits?.source };
    if (plan.commits?.comparison) candidates.comparison = plan.commits.comparison;
    for (const [label, sha] of Object.entries(candidates)) {
        const row = { label, runtime, sha, versions: current, measurements: {} };
        rows.push(row);
        report.rows.push(row);
        try {
            prepareVariant(row, selectedRequest(row, current, sha), jobs, rows);
        } catch (error) {
            row.error = error.message;
        }
    }
    return { jobs, rows };
}

function measure({ scenario, cwd, metric, runtime }) {
    if (metric.error) return;
    try {
        const line = runSample(cwd, scenario);
        const [tag, ms, warmup, version, pid] = line.split(' ');
        const duration = Number(ms);
        if (tag !== 'sample' || !Number.isFinite(duration) || duration <= 0 || (runtime.patch && version !== runtime.patch))
            throw new Error('Invalid sample or runtime: ' + line);
        metric.samples.push({ ms: duration, warmup: Number(warmup), version, pid });
    } catch (error) {
        metric.error = error.message;
    }
}

function runSample(cwd, scenario, extra = []) {
    const exe = platform === 'Win32' ? 'Benchmark.exe' : 'Benchmark';
    const entry = cases[scenario];
    if (entry) return execute(join(cwd, exe), [
        entry.pdf, scenario, '--case', ...entry.args, ...extra
    ], cwd).split('\n').at(-1);
    const args = scenario.startsWith('sizes') || scenario.startsWith('render-async')
        ? [document.pdf, scenario, document.expected, String(documentDpi)]
        : [fixture, scenario];
    return execute(join(cwd, exe), [...args, ...extra], cwd).split('\n').at(-1);
}

function measureMemory({ scenario, cwd, metric }) {
    if (metric.error) return;
    try {
        const line = runSample(cwd, scenario, ['--memory']);
        const [tag, ...fields] = line.split(' ');
        const values = fields.map(Number);
        const [peakBytes, workers, samples, intervalMs, retainedBytes, allocatedBytes] = values;
        if (tag !== 'memory' || ![4, 6].includes(values.length) || !values.every(Number.isSafeInteger) ||
            peakBytes <= 0 || workers < 0 || samples <= 0 || intervalMs <= 0)
            throw new Error('Invalid memory sample: ' + line);
        metric.memory = { peakBytes, workers, samples, intervalMs, limitedCoverage: samples < 3 };
        if (retainedBytes >= 0) metric.memory.retainedBytes = retainedBytes;
        if (allocatedBytes >= 0) metric.allocatedBytes = allocatedBytes;
    } catch (error) {
        metric.memoryError = error.message;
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
        if (metric.memoryError) row.error ??= metric.memoryError;
    }
    summarizeSpeedup(row.measurements, 'jpeg', ['cold', 'warm']);
    summarizeSpeedup(row.measurements, renderScenarios[0], renderScenarios.slice(1));
    for (const mode of renderScenarios) {
        const metric = row.measurements[mode];
        if (metric?.ms) metric.pagesPerSecond = documentPageCount * 1000 / metric.ms;
    }
}

function summarizeSpeedup(measurements, serial, parallel) {
    const baseline = measurements[serial]?.ms;
    if (!baseline) return;
    for (const mode of parallel) {
        const metric = measurements[mode];
        if (metric?.ms) metric.speedup = baseline / metric.ms;
    }
}

for (const runtime of runtimeList) {
    try {
        const { jobs, rows } = prepare(runtime);
        console.log(runtime.tfm, jobs.length + ' measurements per pass');
        for (let i = 0; i < repetitions; i++) {
            console.log(runtime.tfm, 'timing pass', i + 1, 'of', repetitions);
            // Alternate ordering to reduce bias from runner load and filesystem caches.
            if (i) jobs.reverse();
            for (const job of jobs) measure(job);
        }
        // Use a separate process so RSS polling does not affect timing samples.
        console.log(runtime.tfm, 'memory measurements');
        for (const job of jobs) measureMemory(job);
        for (const row of rows) {
            if (row.sameAs) row.error = rows.find(r => r.label === row.sameAs).error;
            else summarize(row);
            console.log(runtime.tfm, row.label, row.error ?? row.skipped ?? row.measurements.jpeg?.ms);
        }
        compareRuntime(report, rows);
        for (const row of rows) {
            if (row.sameAs) delete row.measurements;
        }
    } catch (error) {
        report.errors.push(runtime.tfm + ': ' + error.message);
    }
    save();
}
save(true);
