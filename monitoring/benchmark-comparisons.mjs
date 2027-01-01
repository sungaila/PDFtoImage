const serial = new Set(['pages', 'jpeg', 'sizes', 'render-async']);

function component(name) {
    if (name.startsWith('SkiaSharp')) return 'Skia';
    if (name.startsWith('bblanchon.PDFium.')) return 'Pdfium';
    if (name === 'PDFtoImage') return 'Core';
    if (name === 'PDFtoImage.Parallel') return 'Parallel';
    return name;
}

function packageChanges(before, after) {
    const names = new Set([...Object.keys(before), ...Object.keys(after)]);
    return [...names].filter(name => before[name] !== after[name])
        .map(name => ({ name, before: before[name] ?? null, after: after[name] ?? null }));
}

function attribution(packages, source) {
    const changed = new Set(packages.map(p => component(p.name)));
    if (source) {
        changed.delete('Core');
        changed.delete('Parallel');
        return changed.size ? 'Combined' : 'Source';
    }
    if (!changed.size) return 'Unchanged';
    return changed.size === 1 ? [...changed][0] : 'Combined';
}

function timeChange(metric, baseline) {
    const noiseMs = Math.max(0.10 * baseline.ms, 3 * (metric.mad + baseline.mad));
    const delta = (metric.ms / baseline.ms - 1) * 100;
    const direction = delta > 0 ? 'slower' : 'faster';
    const trend = Math.abs(metric.ms - baseline.ms) <= noiseMs ? 'within noise' : direction;
    return { delta, noiseMs, trend };
}

// Row labels are unique within a runner report and target framework. All metrics
// referenced here were measured together, even for an older source revision.
function compare(report, candidate, reference, show, include = () => true) {
    if (!reference || candidate === reference) return;
    const pair = {
        tfm: candidate.runtime.tfm, candidate: candidate.label, reference: reference.label,
        baseSha: reference.sha, headSha: candidate.sha, scenarios: {}
    };
    report.comparisons.push(pair);
    if (reference.sameAs === candidate.label) {
        pair.status = 'same-build';
        return;
    }
    if (pair.baseSha && pair.headSha && pair.baseSha !== pair.headSha)
        pair.commitRange = 'https://github.com/sungaila/PDFtoImage/compare/' + pair.baseSha + '...' + pair.headSha;
    if (reference.skipped || !candidate.graph || !reference.graph) {
        pair.status = reference.skipped ?? 'unavailable';
        pair.reason = reference.error ?? candidate.error;
        return;
    }

    pair.packages = packageChanges(reference.graph, candidate.graph);
    pair.change = attribution(pair.packages, candidate.sha !== reference.sha);
    pair.status = candidate.error || reference.error ? 'partial' : 'measured';
    compareMeasurements(pair, candidate, reference, show, include);
}

function compareMeasurements(pair, candidate, reference, show, include) {
    const modes = new Set([...Object.keys(candidate.measurements), ...Object.keys(reference.measurements)]);
    for (const mode of modes) {
        if (!include(mode)) continue;
        const metric = candidate.measurements[mode];
        const baseline = reference.measurements[mode];
        if (!metric?.ms || !baseline?.ms) {
            pair.status = 'partial';
            pair.scenarios[mode] = { status: 'unavailable' };
            continue;
        }
        // A change to Parallel cannot explain a change in a serial workload.
        if (pair.change === 'Parallel' && (serial.has(mode) || report.scenarios?.[mode]?.parallel === false)) continue;
        const result = timeChange(metric, baseline);
        pair.scenarios[mode] = { ...result, referenceMs: baseline.ms, candidateMs: metric.ms,
            referencePeakBytes: baseline.memory?.peakBytes, candidatePeakBytes: metric.memory?.peakBytes };
        if (show) Object.assign(metric, result, { reference: reference.label, change: pair.change });
    }
}

export function compareRuntime(report, rows) {
    const byLabel = Object.fromEntries(rows.map(row => [row.label, row]));
    if (byLabel.candidate) {
        compare(report, byLabel.candidate, byLabel.comparison, true);
        return;
    }
    const { release, master, previous, Core, dependencies = previous } = byLabel;
    compare(report, master, release, true);
    compare(report, master, byLabel['master-previous'], false);
    compare(report, release, byLabel['release-default'], false);
    if (!previous) return;

    for (const row of [byLabel.Pdfium, byLabel.Skia, byLabel.dependencies]) {
        if (row) compare(report, row, previous, true);
    }
    const beforeCore = dependencies.error ? previous : dependencies;
    if (Core && !Core.error) {
        compare(report, Core, beforeCore, true);
        compare(report, release, Core, true, mode => !serial.has(mode));
        compare(report, release, beforeCore, true, mode => serial.has(mode));
    } else {
        compare(report, release, beforeCore, true);
    }
    if ((Core && !Core.error) || beforeCore !== previous) compare(report, release, previous, false);
}
