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
let chartLoader;

function charts() {
    chartLoader ??= new Promise((resolve, reject) => {
        const script = document.createElement('script');
        script.src = 'https://cdn.jsdelivr.net/npm/chart.js@4.5.1/dist/chart.umd.min.js';
        script.integrity = 'sha384-jb8JQMbMoBUzgWatfe6COACi2ljcDdZQ2OxczGA3bGNeWe+6DChMTBJemed7ZnvJ';
        script.crossOrigin = 'anonymous';
        script.onload = resolve;
        script.onerror = () => {
            chartLoader = null;
            reject(new Error('Charts unavailable. The measurements are listed below.'));
        };
        document.head.append(script);
    });
    return chartLoader;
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

function comparableScenario(reference, candidate, mode) {
    const expected = reference.scenarios?.[mode];
    const actual = candidate.scenarios?.[mode];
    if (expected || actual) {
        return expected && actual && expected.version === actual.version && expected.fixture === actual.fixture &&
            expected.pages === actual.pages && expected.dpi === actual.dpi && expected.workers === actual.workers &&
            expected.queries === actual.queries && expected.encoding === actual.encoding &&
            expected.width === actual.width && expected.height === actual.height && expected.quality === actual.quality &&
            expected.warmup === actual.warmup && expected.concurrency === actual.concurrency &&
            expected.format === actual.format && expected.pageIndex === actual.pageIndex;
    }
    return reference.suite === candidate.suite && reference.fixture === candidate.fixture;
}

function benchmarkLines(history, report, tfm, scenarios, memory) {
    const comparableReports = history.map(run => {
        const earlier = run.reports.find(r => r.platform === report.platform);
        if (earlier?.arch !== report.arch) return null;
        return earlier;
    });
    const lines = [];
    for (const label of ['release', 'master']) {
        const rows = comparableReports.map(earlier => earlier?.rows.find(r => r.label === label && r.runtime.tfm === tfm));
        const source = label === 'master';
        for (const [i, mode] of scenarios.entries()) {
            const data = rows.map((row, index) => {
                if (!row || !comparableScenario(report, comparableReports[index], mode)) return null;
                return chartValue(row.measurements[mode], memory);
            });
            const color = palette[i + (source ? 3 : 0)];
            lines.push({ label: label + ' · ' + modes[mode], data, borderColor: color,
                backgroundColor: color, borderDash: source ? [6, 4] : [] });
        }
    }
    return lines;
}

function benchmarkView(ui, run, history) {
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
    const memory = ui.metric.value === 'memory';
    ui['bars-title'].textContent = memory ? 'Sampled peak RSS per job · MiB' : 'Time per job · ms';
    ui['lines-title'].textContent = memory ? 'Sampled peak RSS history · MiB' : 'Median time · ms';
    renderBenchmarkTable(ui, rows, scenarios, revision);
    return {
        bars: { labels: rows.map(r => r.label), datasets: scenarios.map((mode, i) => ({
            label: modes[mode], backgroundColor: palette[i], data: rows.map(r => chartValue(r.measurements[mode], memory))
        })) },
        lines: benchmarkLines(history, report, tfm, scenarios, memory)
    };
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

export function mount(host, kind) {
    const ui = {};
    for (const name of ['state', 'content', 'run', 'context', 'platform', 'runtime', 'scenario', 'metric', 'job', 'columns',
        'rows', 'details', 'errors', 'lines', 'bars', 'bars-title', 'lines-title', 'refresh', 'range', 'more'])
        ui[name] = host.querySelector('[data-' + name + ']');

    const controller = new AbortController();
    const base = `https://raw.githubusercontent.com/sungaila/PDFtoImage/${kind}-data/`;
    const canary = kind === 'canary';
    let index;
    let history = [];
    let scanned = 0;
    let plots = [];
    let fetched;

    async function request(file) {
        const response = await fetch(base + file, { cache: 'no-store', signal: controller.signal });
        if (!response.ok) throw new Error('Data archive returned HTTP ' + response.status);
        return response.json();
    }

    function draw() {
        if (!history.length || controller.signal.aborted) return;
        const run = history.find(r => r.id === ui.run.value) ?? history[0];
        options(ui.platform, run.reports.map(r => [r.platform, platforms[r.platform]]));
        ui.job.href = 'https://github.com/sungaila/PDFtoImage/actions/runs/' + run.id.split('-')[0];
        ui.errors.textContent = run.reports.filter(r => !canary || r.platform === ui.platform.value).flatMap(r =>
            [...r.errors, ...r.rows.map(row => row.error).filter(Boolean)].map(message => platforms[r.platform] + ' · ' + message)
        ).join('\n');
        for (const box of [ui.columns, ui.rows, ui.details]) box.replaceChildren();
        const chronological = history.slice().reverse();
        const view = canary ? canaryView(ui, run, chronological) : benchmarkView(ui, run, chronological);
        ui.range.textContent = `${history.length} runs · last fetched ${dateTime(fetched)}`;
        ui.more.hidden = scanned >= index.runs.length;
        plots.forEach(plot => plot.destroy());
        plots = [];
        if (!globalThis.Chart) {
            ui.errors.append('\nCharts unavailable. Results are listed below.');
            return;
        }

        for (const type of ['bar', 'line']) {
            const bar = type === 'bar';
            const data = bar ? view.bars : {
                labels: chronological.map(r => r.date.slice(0, 10)), datasets: view.lines
            };
            const text = getComputedStyle(host).color;
            plots.push(new Chart(bar ? ui.bars : ui.lines, {
                type, data, options: {
                    responsive: true, maintainAspectRatio: false, animation: false, color: text,
                    interaction: { intersect: false, mode: 'index' },
                    plugins: {
                        legend: { position: 'bottom', labels: { boxWidth: 12, color: text } },
                        tooltip: {
                            callbacks: {
                                afterBody(items) {
                                    if (bar || canary || !items.length) return;
                                    const point = chronological[items[0].dataIndex];
                                    const record = point.reports.find(r => r.platform === ui.platform.value);
                                    const release = record?.rows.find(r => r.label === 'release' && r.runtime.tfm === ui.runtime.value);
                                    return release ? [versions(release), record.image, point.sha?.slice(0, 8)].filter(Boolean) : [];
                                }
                            }
                        }
                    },
                    scales: {
                        x: { stacked: canary && bar, grid: { display: false }, ticks: { color: text, maxTicksLimit: 6 } },
                        y: { stacked: canary && bar, beginAtZero: true, ticks: { color: text, precision: canary ? 0 : undefined },
                            grid: { color: 'rgba(125,135,145,.2)' } }
                    }
                }
            }));
        }
    }

    async function loadBatch(records, start) {
        const results = [];
        let offset = start;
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
        return { results, offset };
    }

    async function load(append) {
        ui.refresh.disabled = ui.more.disabled = true;
        ui.state.textContent = 'Loading results…';
        try {
            const next = append ? index : await request('index.json');
            if (next.kind !== kind || next.schema !== 1) throw new Error('Unsupported archive format');
            if (!next.runs.length) {
                ui.content.hidden = true;
                ui.state.textContent = 'Awaiting the first published run.';
                return;
            }
            const { results, offset } = await loadBatch(next.runs, append ? scanned : 0);
            if (!append && !results.length) {
                ui.content.hidden = true;
                ui.state.textContent = 'No results available.';
                return;
            }
            await charts().catch(() => {});
            if (controller.signal.aborted) return;
            fetched = new Date();
            index = next;
            scanned = offset;
            history = append ? history.concat(results) : results;
            options(ui.run, history.map(r => [r.id, dateTime(r.date)]));
            if (!append) ui.run.selectedIndex = 0;
            const hours = Math.floor((Date.now() - Date.parse(history[0].date)) / 3600000);
            const stale = hours > (canary ? 48 : 192);
            ui.state.classList.toggle('stale', stale);
            ui.state.textContent = `${stale ? 'Overdue · ' : ''}Latest run ${hours < 1 ? 'less than an hour' : hours + ' h'} ago`;
            ui.content.hidden = false;
            draw();
        } catch (error) {
            if (!controller.signal.aborted) ui.state.textContent = 'Could not load results. ' + error.message;
        } finally {
            ui.refresh.disabled = ui.more.disabled = false;
        }
    }

    ui.refresh.onclick = () => load(false);
    ui.more.onclick = () => load(true);
    host.onchange = draw;
    const theme = new MutationObserver(draw);
    theme.observe(document.documentElement, { attributes: true, attributeFilter: ['data-bs-theme'] });
    void load(false);
    return {
        dispose() {
            controller.abort();
            theme.disconnect();
            plots.forEach(plot => plot.destroy());
        }
    };
}
