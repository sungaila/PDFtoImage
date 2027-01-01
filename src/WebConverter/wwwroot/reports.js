import { benchmarkSummary, canarySummary, setupPins } from './report-overview.js';
import { reportPath, reportRoute, validRunId } from './report-route.mjs';
import { recentCanaryResults } from './canary-history.mjs';

const colors = { green: '#198754', yellow: '#e5a317', red: '#d64550' };
const states = { green: 'Passed', yellow: 'Bytes differ · identical pixels', red: 'Failed' };
const platforms = { Win32: 'Windows', Linux: 'Ubuntu', macOS: 'macOS' };
const modes = {
    pages: 'Page count', jpeg: 'PDFtoImage', cold: 'Worker encoding · cold', warm: 'Worker encoding · warm',
    'encoding-async-jpeg': 'JPEG', 'encoding-async-png': 'PNG', 'encoding-async-webp': 'WebP',
    sizes: 'PDFtoImage', 'sizes-parallel': 'Parallel',
    'render-async': 'PDFtoImage', 'render-async-cold': 'Parallel · cold', 'render-async-warm': 'Parallel · warm'
};
const benchmarkGroups = {
    jpeg: { label: '20 pages to JPEG', modes: ['jpeg', 'cold', 'warm'] },
    encoding: {
        label: 'EncodingAsync · Parallel · 1 page',
        modes: ['encoding-async-jpeg', 'encoding-async-png', 'encoding-async-webp']
    },
    pages: { label: 'Page count', modes: ['pages'] },
    sizes: { label: 'Page sizes', modes: ['sizes', 'sizes-parallel'] },
    render: { label: 'Async rendering', modes: ['render-async', 'render-async-cold', 'render-async-warm'] }
};
const legacyVariants = {
    Control: 'Package defaults', A: 'Latest PDFium', B: 'Latest SkiaSharp', C: 'Latest PDFium and SkiaSharp'
};
const palette = ['#198754', '#3185d3', '#9656ce', '#dc8621', '#c84471', '#288986', '#777db5'];
const dateTime = value => new Date(value).toLocaleString();
function format(ms) {
    if (ms == null) return '—';
    return ms.toFixed(ms < 10 ? 3 : 1);
}
const framework = tfm => tfm === 'net481' ? '.NET Framework 4.8.1' : tfm.replace('net', '.NET ');
const reportCache = globalThis.caches?.open('pdftoimage-reports-' + document.baseURI).catch(() => null);
const charts = () => import('./lib/chart.js/chart.umd.min.js');

async function enableSync() {
    if (!navigator.serviceWorker || !await reportCache) return;
    const { periodicSync } = await navigator.serviceWorker.ready;
    if (periodicSync && !(await periodicSync.getTags()).includes('report-overviews'))
        await periodicSync.register('report-overviews', { minInterval: 24 * 60 * 60 * 1000 });
}

function element(tag, text) {
    const node = document.createElement(tag);
    node.textContent = text;
    return node;
}

function options(select, choices) {
    const selected = select.value;
    select.replaceChildren(...choices.map(([value, name]) => new Option(name, value)));
    if (choices.some(([key]) => key === selected)) select.value = selected;
}

function tableRow(container, values, tag = 'td') {
    const tr = document.createElement('tr');
    for (const value of values) {
        const cell = document.createElement(tag);
        cell.append(value ?? '—');
        tr.append(cell);
    }
    container.append(tr);
}

function detail(container, heading, content) {
    const node = document.createElement('details');
    node.append(element('summary', heading), element('pre', content));
    container.append(node);
}

function versions(row) {
    const v = row.versions;
    return `PDFtoImage ${v.Core}${v.Parallel ? ' · Parallel ' + v.Parallel : ''} · PDFium ${v.Pdfium} · SkiaSharp ${v.Skia}`;
}

function canaryView(ui, report) {
    ui.context.textContent = [
        platforms[report.platform], report.arch, states[report.status], report.image,
        `${report.rows.filter(r => r.reused).length} reused combinations`
    ].filter(Boolean).join(' · ');
    tableRow(ui.columns, ['Runtime', 'Dependency checks', 'PDFtoImage', 'Parallel', 'PDFium', 'SkiaSharp', 'Tests', 'Result', 'Tested'], 'th');
    for (const row of report.rows) {
        const flag = element('span', states[row.status]);
        flag.className = 'flag';
        flag.style.setProperty('--dot', colors[row.status]);
        const checks = document.createElement('div');
        const labels = row.variants.map(value => legacyVariants[value] ?? value);
        checks.append(...labels.map(label => element('div', label)));
        tableRow(ui.rows, [row.runtime.patch ? '.NET ' + row.runtime.patch : framework(row.runtime.tfm), checks, row.versions.Core, row.versions.Parallel,
            row.versions.Pdfium, row.versions.Skia, row.count, flag, dateTime(row.tested) + (row.reused ? ' · reused' : '')]);
        const issues = (row.failures ?? []).map(f => f.name + ' · ' + f.message);
        const packageName = row.versions.Parallel ? 'Parallel' : 'PDFtoImage';
        detail(ui.details, framework(row.runtime.tfm) + ' · ' + packageName + ' · ' + states[row.status],
            [row.error, ...issues, ...labels, versions(row), row.framework, row.revision, row.image, JSON.stringify(row.native, null, 2)].filter(Boolean).join('\n'));
    }
    const tfms = [...new Set(report.rows.map(r => r.runtime.tfm))];
    const count = (rows, status) => rows.filter(r => r.status === status).length;
    return {
        bars: { labels: tfms.map(framework), datasets: Object.keys(colors).map(status => ({
            label: states[status], backgroundColor: colors[status],
            data: tfms.map(tfm => count(report.rows.filter(r => r.runtime.tfm === tfm), status))
        })) }
    };
}

function formatChange(metric) {
    if (metric?.delta == null) return '—';
    const sign = metric.delta > 0 ? '+' : '';
    return `${sign}${metric.delta.toFixed(1)}% · ${metric.trend} · ${metric.change} vs ${metric.reference}`;
}

function measurementValues(metric, encoding, throughput) {
    const values = [format(metric?.ms), formatMemory(metric), format(metric?.mad),
        metric?.warmup ? format(metric.warmup) : '—'];
    if (!encoding) values.push(metric?.speedup ? metric.speedup.toFixed(2) + '×' : '—');
    if (throughput) values.push(format(metric?.pagesPerSecond));
    values.push(formatChange(metric));
    return values;
}

function renderBenchmarkTable(ui, rows, scenarios, names, report, tfm) {
    const encoding = ui.scenario.value === 'encoding';
    const throughput = ui.scenario.value === 'render';
    const columns = ['Build', 'Scenario', 'Median (ms)', 'Sampled peak RSS (MiB)', 'Spread (ms)', 'Warmup (ms)'];
    if (!encoding) columns.push('Speedup');
    if (throughput) columns.push('Pages/s');
    const metrics = rows.flatMap(row => scenarios.map(mode => row.measurements[mode]));
    const retained = metrics.some(metric => metric?.memory?.retainedBytes != null);
    const allocated = metrics.some(metric => metric?.allocatedBytes != null);
    if (retained) columns.push('Final RSS (MiB)');
    if (allocated) columns.push('Allocated host bytes/query');
    tableRow(ui.columns, [...columns, 'Same-run change'], 'th');
    for (const row of rows) {
        const { label, measurements } = row;
        const version = encoding ? row.versions.Parallel : row.versions.Core;
        const source = row.sha?.slice(0, 8) ?? version ?? '—';
        for (const mode of scenarios) {
            const metric = measurements[mode];
            const values = measurementValues(metric, encoding, throughput);
            const change = element('div', values.pop());
            for (const pair of report.comparisons ?? []) {
                if (pair.tfm !== tfm || pair.candidate !== label || pair.reference === metric?.reference) continue;
                if (pair.reference === 'release-default') continue;
                const measured = pair.scenarios?.[mode];
                const reference = pair.baseSha?.slice(0, 8) ?? pair.reference;
                if (measured?.delta != null) {
                    const delta = measured.candidateMs - measured.referenceMs;
                    change.append(element('div', formatChange({ ...measured, reference, change: pair.change }) +
                        ' (' + (delta > 0 ? '+' : '') + format(delta) + ' ms)'));
                } else if (pair.reference === 'master-previous') {
                    change.append(element('div', 'Previous master · ' + (pair.reason ?? pair.status)));
                }
            }
            if (ui.scenario.value === 'tiling-dpi' && mode.endsWith('-on')) {
                const off = measurements[mode.replace(/-on$/, '-off')];
                if (off?.ms > 0 && metric?.ms != null)
                    change.append(element('div', ((metric.ms / off.ms - 1) * 100).toFixed(1) + '% vs tiling off'));
            }
            if (retained) values.push(format(metric?.memory?.retainedBytes == null ? null : metric.memory.retainedBytes / 1048576));
            if (allocated) values.push(metric?.allocatedBytes?.toLocaleString());
            tableRow(ui.rows, [label + ' ' + source, names[mode] ?? mode, ...values, change]);
        }
        detail(ui.details, label + ' · ' + versions(row),
            [row.error, row.unavailable, JSON.stringify({ runtime: row.runtime, measurements, packages: row.graph }, null, 2)].filter(Boolean).join('\n'));
    }
}

function memoryMiB(measurement) {
    const bytes = measurement?.memory?.peakBytes;
    return bytes == null ? null : bytes / (1024 * 1024);
}

function formatMemory(measurement) {
    const value = format(memoryMiB(measurement));
    return measurement?.memory?.limitedCoverage ? value + ' (few samples)' : value;
}

function chartValue(measurement, memory) {
    return memory ? memoryMiB(measurement) : measurement?.ms ?? null;
}

function benchmarkView(ui, run, wanted, select) {
    const report = run.reports.find(r => r.platform === ui.platform.value);
    const tfms = [...new Set(report.rows.map(r => r.runtime.tfm))];
    select(ui.runtime, tfms.map(tfm => [tfm, framework(tfm)]), 'runtime', wanted);
    const tfm = ui.runtime.value;
    const builds = report.rows.filter(r => r.runtime.tfm === tfm);
    const available = new Set(builds.flatMap(row => Object.keys(row.measurements)));
    const groups = new Map(Object.entries(benchmarkGroups));
    const names = { ...modes };
    for (const [mode, definition] of Object.entries(report.scenarios ?? {})) {
        if (!definition.group || !definition.label) continue;
        if (!groups.has(definition.group)) groups.set(definition.group, { label: definition.groupLabel, modes: [] });
        groups.get(definition.group).modes.push(mode);
        names[mode] = definition.label;
    }
    const choices = [...groups].filter(([, group]) => group.modes.some(mode => available.has(mode)));
    select(ui.scenario, choices.map(([key, group]) => [key, group.label]), 'scenario', wanted);
    const group = groups.get(ui.scenario.value);
    let scenarios = group?.modes.filter(mode => available.has(mode)) ?? [];
    const resolution = ui.scenario.value === 'tiling-dpi';
    ui.dpi.parentElement.hidden = !resolution;
    if (resolution) {
        const dpis = [...new Set(scenarios.map(mode => report.scenarios[mode].dpi))].sort((a, b) => a - b);
        select(ui.dpi, dpis.map(dpi => [String(dpi), dpi + ' DPI']), 'dpi', wanted);
        scenarios = scenarios.filter(mode => String(report.scenarios[mode].dpi) === ui.dpi.value);
    } else {
        options(ui.dpi, []);
    }
    const rows = ui.scenario.value === 'encoding'
        ? builds.filter(row => scenarios.some(mode => row.measurements[mode])) : builds;
    const revision = run.sha?.slice(0, 8);
    const context = [run.type === 'comparison' ? 'Direct comparison' : null,
        report.cpu, report.arch, report.os, report.image, rows[0]?.runtime.patch, revision && 'Workflow ' + revision];
    ui.context.textContent = context.filter(Boolean).join(' · ');
    const perQuery = scenarios.length > 0 && scenarios.every(mode => report.scenarios?.[mode]?.queries);
    ui['time-heading'].textContent = perQuery ? 'Time per query · ms' : 'Time per job · ms';
    renderBenchmarkTable(ui, rows, scenarios, names, report, tfm);
    const bars = memory => ({
        labels: rows.map(r => r.label),
        datasets: scenarios.map((mode, i) => ({
            label: names[mode], backgroundColor: palette[i], data: rows.map(r => chartValue(r.measurements[mode], memory))
        }))
    });
    return { bars: bars(false), memory: bars(true) };
}

function validRow(row, canary) {
    if (!row?.versions || typeof row.runtime?.tfm !== 'string') return false;
    if (canary) {
        return Array.isArray(row.variants) && Object.hasOwn(states, row.status) &&
            (row.failures == null || (Array.isArray(row.failures) && row.failures.every(f => f != null)));
    }
    return row.measurements && Object.values(row.measurements).every(m => m &&
        [m.ms, m.mad, m.warmup, m.delta, m.speedup, m.pagesPerSecond, m.memory?.peakBytes]
            .every(value => value == null || Number.isFinite(value)));
}

function validRun(run, id, canary) {
    return run?.id === id && typeof run.date === 'string' && Number.isFinite(Date.parse(run.date)) &&
        (run.sha == null || typeof run.sha === 'string') && Array.isArray(run.reports) && run.reports.length > 0 &&
        run.reports.every(report => report && Object.hasOwn(platforms, report.platform) &&
            Array.isArray(report.errors) && Array.isArray(report.rows) && report.rows.every(row => validRow(row, canary)));
}

function createPlot(canvas, { type, data, stacked = false, single = false, callbacks, plugins = [], statusLabels }) {
    const color = getComputedStyle(canvas).color;
    return new Chart(canvas, {
        type, data, plugins, options: {
            responsive: true, maintainAspectRatio: false, animation: false, color,
            interaction: { intersect: false, mode: 'index' },
            plugins: {
                legend: { display: !single && !statusLabels, position: 'bottom', labels: { boxWidth: 12, color, usePointStyle: type === 'line' } },
                tooltip: { callbacks, displayColors: !single, bodyFont: { size: 11 } }
            },
            scales: {
                x: { stacked, offset: type === 'bar' || single, grid: { display: false }, ticks: { color, maxTicksLimit: 6 } },
                y: statusLabels
                    ? { type: 'category', labels: statusLabels, reverse: true, offset: true, ticks: { color } }
                    : { stacked, beginAtZero: true, grace: single ? '25%' : 0, ticks: { color, precision: stacked ? 0 : undefined },
                        grid: { color: 'rgba(125,135,145,.2)' } }
            }
        }
    });
}

function updateStatus(state, date, canary) {
    const hours = Math.max(0, Math.floor((Date.now() - Date.parse(date)) / 3600000));
    const stale = hours > (canary ? 48 : 192);
    state.classList.toggle('stale', stale);
    state.textContent = (stale ? 'Overdue · ' : '') + 'Latest run ' + (hours < 1 ? 'less than an hour' : hours + ' h') + ' ago';
}

function selectSeries(ui, series) {
    const runner = s => [platforms[s.platform], s.arch, framework(s.tfm)].join(' · ');
    const runners = [...new Set(series.map(runner))];
    options(ui.runner, runners.map(name => [name, name]));
    const candidates = series.filter(s => runner(s) === ui.runner.value);
    const dpi = ui['overview-dpi'];
    const resolutions = [...new Set(candidates.map(s => s.dpi).filter(Boolean))].sort((a, b) => a - b);
    options(dpi, resolutions.map(value => [String(value), value + ' DPI']));
    const setups = candidates.filter(s => !s.dpi || s.dpi === resolutions[0]);
    const counts = new Map();
    const choices = setups.map(s => {
        const n = (counts.get(s.group) ?? 0) + 1;
        counts.set(s.group, n);
        const label = s.label ?? benchmarkGroups[s.group]?.label ?? s.group;
        return [s.group + n, n === 1 ? label : label + ' · older setup ' + (n - 1)];
    });
    options(ui.workload, choices);
    const selected = setups[ui.workload.selectedIndex];
    dpi.parentElement.hidden = !selected.dpi;
    if (!selected.dpi) return selected;
    const setupIndex = setups.filter(s => s.group === selected.group).indexOf(selected);
    const matching = candidates.filter(s => s.group === selected.group && String(s.dpi) === dpi.value);
    return matching[setupIndex] ?? matching[0] ?? selected;
}

function setupTabs(host, navigate) {
    const tabs = [...host.querySelectorAll('[role=tab]')];
    for (const tab of tabs) {
        tab.onclick = () => {
            if (tab.getAttribute('aria-selected') === 'true') return;
            navigate(tab.id === 'run-tab');
        };
        tab.onkeydown = event => {
            if (!['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(event.key)) return;
            event.preventDefault();
            let next = tabs.find(t => t !== tab);
            if (event.key === 'Home') next = tabs[0];
            if (event.key === 'End') next = tabs.at(-1);
            next.focus();
            next.click();
        };
    }
    return run => {
        for (const tab of tabs) {
            const selected = (tab.id === 'run-tab') === run;
            tab.setAttribute('aria-selected', String(selected));
            tab.tabIndex = selected ? 0 : -1;
            host.querySelector('#' + tab.getAttribute('aria-controls')).hidden = !selected;
        }
    };
}

export function mount(host, kind, navigation, address) {
    const ui = {};
    for (const name of ['state', 'content', 'run', 'context', 'platform', 'runtime', 'scenario', 'job', 'columns',
        'rows', 'details', 'errors', 'second', 'bars', 'refresh', 'range', 'more', 'summary', 'message', 'runner', 'workload',
        'dpi', 'overview-dpi', 'time-heading', 'share', 'share-status', 'share-url',
        'history-chart', 'history-message', 'history-plot'])
        ui[name] = host.querySelector('[data-' + name + ']');

    const controller = new AbortController();
    const base = 'https://raw.githubusercontent.com/sungaila/PDFtoImage/' + kind + '-data/';
    const canary = kind === 'canary';
    const overview = host.querySelector('#overview');
    let remaining = [];
    let records = [];
    let route = reportRoute(kind, address, document.baseURI);
    let currentPath = reportPath(kind, route.run ? route.selection : null);
    let selectionErrors = [];
    let history = [];
    let canaryHistory = [];
    let canaryHistoryUnavailable = false;
    let summary;
    let cachedSummary = false;
    let cachedRuns = false;
    let generation = 0;
    const plots = [];

    async function request(file) {
        const response = await fetch(base + file, { cache: 'no-store', signal: controller.signal });
        if (!response.ok) throw new Error('Data archive returned HTTP ' + response.status);
        return response.json();
    }

    // Store only validated snapshots. Storage failures must not break online reports.
    async function snapshot(file, download) {
        const cache = await reportCache;
        const key = base + file;
        try {
            if (cache && !navigator.onLine) throw new Error('You are offline.');
            const data = await download();
            if (cache && !controller.signal.aborted)
                await cache.put(key, Response.json(data)).catch(() => {});
            return { data, cached: false };
        } catch (error) {
            if (controller.signal.aborted || !cache) throw error;
            const saved = await cache.match(key);
            if (!saved) throw error;
            return { data: await saved.json(), cached: true };
        }
    }

    function clearPlots() {
        for (const chart of plots) chart.destroy();
        plots.length = 0;
    }

    function plot(canvas, config) {
        plots.push(createPlot(canvas, config));
    }

    function selectFilter(control, choices, key, wanted) {
        options(control, choices);
        if (!wanted[key]) return;
        if (choices.some(([value]) => value === wanted[key])) control.value = wanted[key];
        else selectionErrors.push('Unavailable ' + key + ': ' + wanted[key] + '. Select another value.');
    }

    function drawRun(wanted) {
        const run = history.find(r => r.id === ui.run.value);
        if (!run) return;
        selectionErrors = [];
        selectFilter(ui.platform, run.reports.map(r => [r.platform, platforms[r.platform]]), 'runner', wanted);
        const [runId, attempt] = run.id.split('-');
        ui.job.href = 'https://github.com/sungaila/PDFtoImage/actions/runs/' + runId + '/attempts/' + attempt;
        const issues = run.reports.filter(r => r.platform === ui.platform.value).flatMap(r =>
            [...r.errors, ...r.rows.map(row => row.error).filter(Boolean)].map(message => platforms[r.platform] + ' · ' + message)
        );
        for (const box of [ui.columns, ui.rows, ui.details]) box.replaceChildren();
        const view = canary ? canaryView(ui, run.reports.find(r => r.platform === ui.platform.value))
            : benchmarkView(ui, run, wanted, selectFilter);
        ui.errors.textContent = [...selectionErrors, ...issues].join('\n');
        ui.share.href = new URL(reportPath(kind, readSelection()), document.baseURI).href;
        if (!globalThis.Chart) {
            ui.errors.append('\nCharts unavailable. Results are listed below.');
            return;
        }
        plot(ui.bars, { type: 'bar', data: view.bars, stacked: canary });
        if (!canary) plot(ui.second, { type: 'bar', data: view.memory });
    }

    function drawCanaryHistory() {
        const runs = canaryHistory;
        const hasResults = runs.some(run => Object.hasOwn(states, run.status));
        const chartReady = hasResults && Boolean(globalThis.Chart);
        ui['history-plot'].hidden = !chartReady;
        const message = ui['history-message'];
        message.hidden = chartReady;
        if (!chartReady) {
            message.textContent = canaryHistoryUnavailable || hasResults
                ? 'Compatibility history unavailable.' : 'No compatibility history available yet.';
            return;
        }

        // The archive already pools runner results, including runner failures.
        plot(ui['history-chart'], {
            type: 'line',
            statusLabels: [states.red, states.yellow, states.green],
            callbacks: {
                title: items => {
                    const run = runs[items[0].dataIndex];
                    return dateTime(run.date) + ' · #' + run.workflowId;
                },
                label: item => item.raw
            },
            data: {
                labels: runs.map(run => run.date.slice(0, 10)),
                datasets: [{
                    data: runs.map(run => states[run.status] ?? null),
                    pointBackgroundColor: runs.map(run => colors[run.status] ?? 'transparent'),
                    pointBorderColor: runs.map(run => colors[run.status] ?? 'transparent'),
                    pointRadius: 4, borderColor: '#75808a', showLine: true
                }]
            }
        });
    }

    function draw(wanted = route.selection) {
        clearPlots();
        if (overview.hidden) {
            if (history.length) drawRun(wanted);
        } else if (canary && summary?.packages) {
            drawCanaryHistory();
        } else if (summary?.series?.length && globalThis.Chart) {
            const series = selectSeries(ui, summary.series);
            const metrics = series.modes ?? benchmarkGroups[series.group].modes;
            benchmarkSummary(overview, series, metrics, series.names ?? modes, plot);
        }
    }

    async function loadSummary(refresh, current) {
        if (refresh || !summary) {
            const result = await snapshot('overview.json', async () => {
                const data = await request('overview.json');
                if (data.kind !== kind || data.schema !== 1) throw new Error('Unsupported overview format');
                return data;
            });
            if (!current()) return;
            summary = result.data;
            cachedSummary = result.cached;
            if (!cachedSummary) void enableSync().catch(() => {});
        }
        if (summary.date) updateStatus(ui.state, summary.date, canary);
        else ui.state.textContent = 'Awaiting the first published run.';
        if (cachedSummary) ui.state.prepend('Cached · ');
        const ready = canary ? summary.packages : summary.series?.length;
        ui.summary.hidden = !ready;
        ui.message.hidden = Boolean(ready);
        if (!ready) {
            ui.message.textContent = 'No measurements available yet.';
            return;
        }
        if (!canary) {
            await charts();
            return;
        }
        canarySummary(overview, summary, states);
        if (refresh || !records.length) {
            try {
                await fetchRuns(false, current);
            } catch {
                if (current()) canaryHistoryUnavailable = true;
            }
        }
        await charts().catch(() => {});
    }

    async function loadBatch(records) {
        const results = [];
        let offset = 0;
        // A whole batch can be missing. Advance by attempted records, not successful downloads.
        while (offset < records.length && !results.length && !controller.signal.aborted) {
            const batch = records.slice(offset, offset + 12);
            const responses = await Promise.allSettled(batch.map(r => fetchRun(r.id)));
            for (const result of responses)
                if (result.status === 'fulfilled') results.push(result.value.data);
            offset += batch.length;
        }
        return { results, offset, fetched: Date.now() };
    }

    function fetchRun(id) {
        if (!validRunId(id)) throw new Error('Invalid run identifier.');
        return snapshot('runs/' + id + '.json', async () => {
            const run = await request('runs/' + id + '.json');
            if (!validRun(run, id, canary)) throw new Error('Invalid archived run.');
            return run;
        });
    }

    async function fetchRuns(append, current) {
        let entries = remaining;
        let cached = false;
        if (!append) {
            const result = await snapshot('index.json', async () => {
                const index = await request('index.json');
                if (index.kind !== kind || index.schema !== 1 || !Array.isArray(index.runs))
                    throw new Error('Unsupported archive format');
                return index;
            });
            entries = result.data.runs.filter(r => validRunId(r.id));
            cached = result.cached;
        }
        const data = await loadBatch(entries);
        if (!current()) return;
        if (!append) {
            records = entries;
            if (canary) {
                canaryHistory = recentCanaryResults(entries);
                canaryHistoryUnavailable = entries.length > 0 && !canaryHistory.length;
            }
        }
        cachedRuns = cached;
        remaining = entries.slice(data.offset);
        const runs = append ? [...history, ...data.results] : data.results;
        history = [...new Map(runs.map(run => [run.id, run])).values()];
        ui.range.textContent = history.length + ' runs · last fetched ' + dateTime(data.fetched);
        ui.more.hidden = !remaining.length;
    }

    function listRuns(id) {
        const order = new Map(records.map((record, i) => [record.id, i]));
        history.sort((a, b) => (order.get(a.id) ?? Infinity) - (order.get(b.id) ?? Infinity));
        options(ui.run, history.map(run => [run.id,
            dateTime(run.date) + ' · #' + run.id + (run.type === 'comparison' ? ' · comparison' : '')]));
        if (id) ui.run.value = id;
    }

    async function loadRuns(refresh, append, current) {
        if (refresh || append || !records.length) await fetchRuns(append, current);
        if (!current()) return;
        const id = route.selection.run ?? history[0]?.id;
        let missingRun = false;
        if (id && !history.some(run => run.id === id)) {
            try {
                if (!records.some(record => record.id === id)) throw new Error('Run not in archive');
                const result = await fetchRun(id);
                if (!current()) return;
                cachedRuns ||= result.cached;
                history.push(result.data);
            } catch {
                if (!current()) return;
                missingRun = true;
            }
        }
        listRuns(id);
        ui.content.hidden = !history.length;
        host.querySelector('#run').classList.toggle('missing-run', missingRun);
        if (missingRun) {
            ui.state.textContent = 'Run ' + id + ' is unavailable. Select another run or refresh.';
            return;
        }
        if (!history.length) {
            ui.state.textContent = records.length ? 'No archived runs could be loaded.' : 'Awaiting the first published run.';
            return;
        }
        updateStatus(ui.state, history[0].date, canary);
        if (cachedRuns) ui.state.prepend('Cached · ');
        await charts().catch(() => {});
    }

    async function load(refresh = false, append = false) {
        const id = ++generation;
        const current = () => id === generation && !controller.signal.aborted;
        clearPlots();
        ui.refresh.disabled = ui.more.disabled = true;
        ui.state.textContent = 'Loading results…';
        ui.message.textContent = '';
        try {
            if (overview.hidden) await loadRuns(refresh, append, current);
            else await loadSummary(refresh, current);
            if (current()) {
                draw();
                if (route.run && ui.run.value && !selectionErrors.length) updateUrl(readSelection(), true);
            }
        } catch (error) {
            if (!current()) return;
            if (overview.hidden) ui.state.textContent = 'Could not load results. ' + error.message;
            else {
                summary = undefined;
                ui.summary.hidden = true;
                ui.state.textContent = 'Overview unavailable. Open Run for individual results.';
            }
        } finally {
            if (current()) ui.refresh.disabled = ui.more.disabled = false;
        }
    }

    function readSelection() {
        return {
            run: ui.run.value, runner: ui.platform.value, runtime: ui.runtime?.value,
            scenario: ui.scenario?.value, dpi: ui.dpi?.value
        };
    }

    function updateUrl(selection, replace = false) {
        const path = reportPath(kind, selection);
        if (path === currentPath) return;
        void navigation.invokeMethodAsync('NavigateReport', path, replace).catch(error => {
            if (!controller.signal.aborted) ui.state.textContent = 'Could not open the report. ' + error.message;
        });
    }

    const activate = setupTabs(host, run => updateUrl(run ? {} : null));
    activate(route.run);
    if (canary) setupPins(host, controller.signal);
    ui.refresh.onclick = () => load(true);
    ui.more.onclick = () => load(false, true);
    host.onchange = event => {
        if (!route.run) {
            draw();
            return;
        }
        if (!ui.run.value) return;
        const selection = readSelection();
        if (event.target === ui.run) {
            updateUrl({ run: selection.run });
            return;
        }
        if (event.target === ui.platform) {
            delete selection.runtime;
            delete selection.scenario;
            delete selection.dpi;
        } else if (event.target === ui.runtime) {
            delete selection.scenario;
            delete selection.dpi;
        } else if (event.target === ui.scenario) {
            delete selection.dpi;
        }
        clearPlots();
        drawRun(selection);
        updateUrl(readSelection());
    };
    ui.share.onclick = async event => {
        if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
        event.preventDefault();
        const url = ui.share.href;
        ui['share-url'].hidden = true;
        try {
            await navigator.clipboard.writeText(url);
            if (ui.share.href === url) ui['share-status'].textContent = 'Link copied';
        } catch {
            if (ui.share.href !== url) return;
            ui['share-status'].textContent = 'Copy this link';
            ui['share-url'].value = url;
            ui['share-url'].hidden = false;
            ui['share-url'].select();
        }
    };
    const theme = new MutationObserver(() => draw());
    theme.observe(document.documentElement, { attributes: true, attributeFilter: ['data-bs-theme'] });
    void load();
    return {
        locationChanged(url) {
            const next = reportRoute(kind, url, document.baseURI);
            const path = reportPath(kind, next.run ? next.selection : null);
            if (path === currentPath) return;
            currentPath = path;
            route = next;
            if (next.run) ui.share.href = new URL(path, document.baseURI).href;
            activate(route.run);
            ui['share-status'].textContent = '';
            ui['share-url'].hidden = true;
            void load();
        },
        dispose() {
            controller.abort();
            theme.disconnect();
            clearPlots();
        }
    };
}
