const colors = { green: '#198754', yellow: '#e5a317', red: '#d64550' };
const states = { green: 'Passed', yellow: 'Bytes differ · identical pixels', red: 'Failed' };
const platforms = { Win32: 'Windows', Linux: 'Ubuntu', macOS: 'macOS' };
const modes = { pages: 'Page count', jpeg: 'PDFtoImage', cold: 'Parallel · cold', warm: 'Parallel · warm' };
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
    const report = run.reports[0];
    ui.context.textContent = `Windows · ${report.arch ?? 'unknown architecture'} · ${report.rows.filter(r => r.reused).length} reused combinations`;
    tableRow(ui.columns, ['Runtime', 'Variants', 'PDFtoImage', 'PDFium', 'SkiaSharp', 'Tests', 'Result', 'Tested'], 'th');
    for (const row of report.rows) {
        const flag = element('span', states[row.status]);
        flag.className = 'flag';
        flag.style.setProperty('--dot', colors[row.status]);
        const label = row.variants.join(' + ');
        tableRow(ui.rows, [row.runtime.patch ? '.NET ' + row.runtime.patch : framework(row.runtime.tfm), label, row.versions.Core,
            row.versions.Pdfium, row.versions.Skia, row.count, flag, dateTime(row.tested) + (row.reused ? ' · reused' : '')]);
        const issues = (row.failures ?? []).map(f => f.name + ' · ' + f.message);
        detail(ui.details, framework(row.runtime.tfm) + ' · ' + label + ' · ' + states[row.status],
            [row.error, ...issues, versions(row), row.framework, row.revision, row.image, JSON.stringify(row.native, null, 2)].filter(Boolean).join('\n'));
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
            data: history.map(r => r.reports[0].rows.length ? count(r.reports[0].rows, status) : null)
        }))
    };
}

function formatChange(metric) {
    if (metric?.delta == null) return '—';
    const sign = metric.delta > 0 ? '+' : '';
    return `${sign}${metric.delta.toFixed(1)}% · ${metric.trend} · ${metric.change} vs ${metric.reference}`;
}

function renderBenchmarkTable(ui, rows, scenarios, revision) {
    tableRow(ui.columns, ['Build', 'Scenario', 'Median (ms)', 'Spread (ms)', 'Warmup (ms)', 'Speedup', 'Same-run change'], 'th');
    for (const row of rows) {
        const { label, measurements } = row;
        const source = label === 'master' ? revision : row.versions.Core;
        for (const mode of scenarios) {
            const m = measurements[mode];
            tableRow(ui.rows, [label + ' ' + source, modes[mode], format(m?.ms), format(m?.mad),
                mode === 'warm' ? format(m?.warmup) : '—', m?.speedup ? m.speedup.toFixed(2) + '×' : '—', formatChange(m)]);
        }
        detail(ui.details, label + ' · ' + versions(row),
            [row.error, row.unavailable, JSON.stringify({ runtime: row.runtime, measurements, packages: row.graph }, null, 2)].filter(Boolean).join('\n'));
    }
}

function benchmarkLines(history, report, tfm, scenarios) {
    const comparableReports = history.map(run => {
        const earlier = run.reports.find(r => r.platform === report.platform);
        if (earlier?.suite !== report.suite || earlier?.fixture !== report.fixture || earlier?.arch !== report.arch) return null;
        return earlier;
    });
    const lines = [];
    for (const label of ['release', 'master']) {
        const rows = comparableReports.map(earlier => earlier?.rows.find(r => r.label === label && r.runtime.tfm === tfm));
        const source = label === 'master';
        for (const [i, mode] of scenarios.entries()) {
            const data = rows.map(row => row?.measurements[mode]?.ms ?? null);
            const color = palette[i + (source ? 3 : 0)];
            lines.push({ label: label + ' · ' + modes[mode], data, borderColor: color,
                backgroundColor: color, borderDash: source ? [6, 4] : [] });
        }
    }
    return lines;
}

function benchmarkView(ui, run, history) {
    options(ui.platform, run.reports.map(r => [r.platform, platforms[r.platform]]));
    const report = run.reports.find(r => r.platform === ui.platform.value);
    const tfms = [...new Set(report.rows.map(r => r.runtime.tfm))];
    options(ui.runtime, tfms.map(tfm => [tfm, framework(tfm)]));
    const tfm = ui.runtime.value;
    const rows = report.rows.filter(r => r.runtime.tfm === tfm);
    const pageCount = ui.scenario.value === 'pages';
    const jpegScenarios = tfm === 'net481' ? ['jpeg'] : ['jpeg', 'cold', 'warm'];
    const scenarios = pageCount ? ['pages'] : jpegScenarios;
    const revision = run.sha?.slice(0, 8);
    const context = [report.cpu, report.arch, report.os, report.image, rows[0]?.runtime.patch, revision];
    ui.context.textContent = context.filter(Boolean).join(' · ');
    ui.method.textContent = (pageCount ? 'Time per query over 50 page counts.' :
        '20 pages at 840 × 1190 px, JPEG quality 85. Speedup is serial time divided by parallel time. Parallel uses two workers. WarmupAsync time is shown separately.') +
        ' Five fresh processes per measurement. Spread is median absolute deviation. Changes within 5% or three times the combined spread are marked within noise.';
    renderBenchmarkTable(ui, rows, scenarios, revision);
    return {
        bars: { labels: rows.map(r => r.label), datasets: scenarios.map((mode, i) => ({
            label: modes[mode], backgroundColor: palette[i], data: rows.map(r => r.measurements[mode]?.ms ?? null)
        })) },
        lines: benchmarkLines(history, report, tfm, scenarios)
    };
}

export function mount(host, kind) {
    const ui = {};
    for (const name of ['state', 'content', 'run', 'context', 'platform', 'runtime', 'scenario', 'job', 'columns',
        'rows', 'details', 'errors', 'lines', 'bars', 'refresh', 'range', 'more', 'method'])
        ui[name] = host.querySelector('[data-' + name + ']');

    const controller = new AbortController();
    const base = `https://raw.githubusercontent.com/sungaila/PDFtoImage/${kind}-data/`;
    const canary = kind === 'canary';
    let index;
    let history = [];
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
        ui.job.href = 'https://github.com/sungaila/PDFtoImage/actions/runs/' + run.id.split('-')[0];
        ui.errors.textContent = run.reports.flatMap(r =>
            [...r.errors, ...r.rows.map(row => row.error).filter(Boolean)].map(message => platforms[r.platform] + ' · ' + message)
        ).join('\n');
        for (const box of [ui.columns, ui.rows, ui.details]) box.replaceChildren();
        const chronological = history.slice().reverse();
        const view = canary ? canaryView(ui, run, chronological) : benchmarkView(ui, run, chronological);
        ui.range.textContent = `${history.length} of ${index.runs.length} runs · last fetched ${dateTime(fetched)}`;
        ui.more.hidden = history.length >= index.runs.length;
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
            const offset = append ? history.length : 0;
            const records = next.runs.slice(offset, offset + 12);
            const results = await Promise.all(records.map(r => request('runs/' + r.id + '.json')));
            await charts().catch(() => {});
            if (controller.signal.aborted) return;
            fetched = new Date();
            index = next;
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
