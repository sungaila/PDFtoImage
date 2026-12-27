import { benchmarkSummary, canarySummary, setupPins } from './report-overview.js';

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

function canaryView(ui, run, history) {
    const selected = r => r.reports.find(p => p.platform === ui.platform.value);
    const report = selected(run);
    const historicalReports = history.map(selected);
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
        })) },
        lines: Object.keys(colors).map(status => ({
            label: states[status], borderColor: colors[status], backgroundColor: colors[status],
            data: historicalReports.map(r => r?.rows.length ? count(r.rows, status) : null)
        }))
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

function renderBenchmarkTable(ui, rows, scenarios, revision) {
    const encoding = ui.scenario.value === 'encoding';
    const throughput = ui.scenario.value === 'render';
    const columns = ['Build', 'Scenario', 'Median (ms)', 'Sampled peak RSS (MiB)', 'Spread (ms)', 'Warmup (ms)'];
    if (!encoding) columns.push('Speedup');
    if (throughput) columns.push('Pages/s');
    tableRow(ui.columns, [...columns, 'Same-run change'], 'th');
    for (const row of rows) {
        const { label, measurements } = row;
        const version = encoding ? row.versions.Parallel : row.versions.Core;
        const source = label === 'master' ? revision : version;
        for (const mode of scenarios) {
            const values = measurementValues(measurements[mode], encoding, throughput);
            tableRow(ui.rows, [label + ' ' + source, modes[mode], ...values]);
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

function benchmarkView(ui, run) {
    const report = run.reports.find(r => r.platform === ui.platform.value);
    const tfms = [...new Set(report.rows.map(r => r.runtime.tfm))];
    options(ui.runtime, tfms.map(tfm => [tfm, framework(tfm)]));
    const tfm = ui.runtime.value;
    const builds = report.rows.filter(r => r.runtime.tfm === tfm);
    const available = new Set(builds.flatMap(row => Object.keys(row.measurements)));
    const groups = Object.entries(benchmarkGroups).filter(([, group]) => group.modes.some(mode => available.has(mode)));
    options(ui.scenario, groups.map(([key, group]) => [key, group.label]));
    const group = benchmarkGroups[ui.scenario.value] ?? benchmarkGroups.jpeg;
    const scenarios = group.modes.filter(mode => available.has(mode));
    const rows = ui.scenario.value === 'encoding'
        ? builds.filter(row => scenarios.some(mode => row.measurements[mode])) : builds;
    const revision = run.sha?.slice(0, 8);
    const context = [report.cpu, report.arch, report.os, report.image, rows[0]?.runtime.patch, revision];
    ui.context.textContent = context.filter(Boolean).join(' · ');
    renderBenchmarkTable(ui, rows, scenarios, revision);
    const bars = memory => ({
        labels: rows.map(r => r.label),
        datasets: scenarios.map((mode, i) => ({
            label: modes[mode], backgroundColor: palette[i], data: rows.map(r => chartValue(r.measurements[mode], memory))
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

function createPlot(canvas, { type, data, stacked = false, single = false, callbacks, plugins = [] }) {
    const color = getComputedStyle(canvas).color;
    return new Chart(canvas, {
        type, data, plugins, options: {
            responsive: true, maintainAspectRatio: false, animation: false, color,
            interaction: { intersect: false, mode: 'index' },
            plugins: {
                legend: { display: !single, position: 'bottom', labels: { boxWidth: 12, color, usePointStyle: type === 'line' } },
                tooltip: { callbacks, displayColors: !single, bodyFont: { size: 11 } }
            },
            scales: {
                x: { stacked, offset: type === 'bar' || single, grid: { display: false }, ticks: { color, maxTicksLimit: 6 } },
                y: { stacked, beginAtZero: true, grace: single ? '25%' : 0, ticks: { color, precision: stacked ? 0 : undefined },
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
    const counts = new Map();
    const choices = candidates.map(s => {
        const n = (counts.get(s.group) ?? 0) + 1;
        counts.set(s.group, n);
        const label = benchmarkGroups[s.group].label;
        return [s.group + n, n === 1 ? label : label + ' · older setup ' + (n - 1)];
    });
    options(ui.workload, choices);
    return candidates[ui.workload.selectedIndex];
}

function setupTabs(host, activate) {
    const tabs = [...host.querySelectorAll('[role=tab]')];
    for (const tab of tabs) {
        tab.onclick = () => {
            if (tab.getAttribute('aria-selected') === 'true') return;
            for (const other of tabs) {
                other.setAttribute('aria-selected', String(other === tab));
                other.tabIndex = other === tab ? 0 : -1;
                host.querySelector('#' + other.getAttribute('aria-controls')).hidden = other !== tab;
            }
            activate();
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
}

export function mount(host, kind) {
    const ui = {};
    for (const name of ['state', 'content', 'run', 'context', 'platform', 'runtime', 'scenario', 'job', 'columns',
        'rows', 'details', 'errors', 'second', 'bars', 'refresh', 'range', 'more', 'summary', 'message', 'runner', 'workload'])
        ui[name] = host.querySelector('[data-' + name + ']');

    const controller = new AbortController();
    const base = 'https://raw.githubusercontent.com/sungaila/PDFtoImage/' + kind + '-data/';
    const canary = kind === 'canary';
    const overview = host.querySelector('#overview');
    let remaining = [];
    let history = [];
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

    function drawRun() {
        const run = history.find(r => r.id === ui.run.value) ?? history[0];
        options(ui.platform, run.reports.map(r => [r.platform, platforms[r.platform]]));
        ui.job.href = 'https://github.com/sungaila/PDFtoImage/actions/runs/' + run.id.split('-')[0];
        ui.errors.textContent = run.reports.filter(r => !canary || r.platform === ui.platform.value).flatMap(r =>
            [...r.errors, ...r.rows.map(row => row.error).filter(Boolean)].map(message => platforms[r.platform] + ' · ' + message)
        ).join('\n');
        for (const box of [ui.columns, ui.rows, ui.details]) box.replaceChildren();
        const chronological = history.slice().reverse();
        const view = canary ? canaryView(ui, run, chronological) : benchmarkView(ui, run);
        if (!globalThis.Chart) {
            ui.errors.append('\nCharts unavailable. Results are listed below.');
            return;
        }
        plot(ui.bars, { type: 'bar', data: view.bars, stacked: canary });
        plot(ui.second, canary
            ? { type: 'line', data: { labels: chronological.map(r => r.date.slice(0, 10)), datasets: view.lines } }
            : { type: 'bar', data: view.memory });
    }

    function draw() {
        clearPlots();
        if (overview.hidden) {
            if (history.length) drawRun();
        } else if (!canary && summary?.series?.length && globalThis.Chart) {
            const series = selectSeries(ui, summary.series);
            benchmarkSummary(overview, series, benchmarkGroups[series.group].modes, plot);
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
        if (canary) canarySummary(overview, summary, states);
        else await charts();
    }

    async function loadBatch(records) {
        const results = [];
        let offset = 0;
        // A whole batch can be missing. Advance by attempted records, not successful downloads.
        while (offset < records.length && !results.length && !controller.signal.aborted) {
            const batch = records.slice(offset, offset + 12);
            const responses = await Promise.allSettled(batch.map(r => request('runs/' + r.id + '.json')));
            responses.forEach((result, i) => {
                if (result.status === 'fulfilled' && validRun(result.value, batch[i].id, canary))
                    results.push(result.value);
            });
            offset += batch.length;
        }
        return { results, offset, fetched: Date.now() };
    }

    async function fetchRuns(refresh, append, current) {
        let records = remaining;
        async function latest() {
            const index = await request('index.json');
            if (index.kind !== kind || index.schema !== 1 || !Array.isArray(index.runs))
                throw new Error('Unsupported archive format');
            records = index.runs;
            const batch = await loadBatch(records);
            if (records.length && !batch.results.length) throw new Error('No results available.');
            return batch;
        }
        // Keep only the first successful batch, without the full archive index.
        const { data, cached = false } = append ? { data: await loadBatch(records) } : await snapshot('runs.json', latest);
        if (!current()) return;
        cachedRuns = cached;
        remaining = cached ? [] : records.slice(data.offset);
        history = append ? history.concat(data.results) : data.results;
        options(ui.run, history.map(r => [r.id, dateTime(r.date)]));
        if (refresh) ui.run.selectedIndex = 0;
        ui.range.textContent = history.length + ' runs · last fetched ' + dateTime(data.fetched);
        ui.more.hidden = !remaining.length;
    }

    async function loadRuns(refresh, append, current) {
        if (refresh || append || !history.length) await fetchRuns(refresh, append, current);
        if (!current()) return;
        ui.content.hidden = !history.length;
        if (!history.length) {
            ui.state.textContent = 'Awaiting the first published run.';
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
            if (current()) draw();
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

    setupTabs(host, () => load());
    if (canary) setupPins(host, controller.signal);
    ui.refresh.onclick = () => load(true);
    ui.more.onclick = () => load(false, true);
    host.onchange = draw;
    const theme = new MutationObserver(draw);
    theme.observe(document.documentElement, { attributes: true, attributeFilter: ['data-bs-theme'] });
    void load();
    return {
        dispose() {
            controller.abort();
            theme.disconnect();
            clearPlots();
        }
    };
}
