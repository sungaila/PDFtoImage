const symbols = { green: '✓', yellow: '!', red: '×' };
const pointStyles = ['circle', 'rectRot', 'triangle'];

function positionPin(button, tip) {
    if (tip.hidden) return;
    const rect = button.getBoundingClientRect();
    const inset = Number.parseFloat(getComputedStyle(document.documentElement).scrollPaddingTop) || 0;
    if (rect.bottom < inset || rect.top > window.innerHeight) {
        tip.hidden = true;
        return;
    }
    const left = rect.left + (rect.width - tip.offsetWidth) / 2;
    tip.style.left = Math.max(8, Math.min(left, window.innerWidth - tip.offsetWidth - 8)) + 'px';
    const cell = button.closest('th').getBoundingClientRect();
    const above = cell.top - tip.offsetHeight;
    tip.style.top = (above < inset + 8 ? cell.bottom : above) + 'px';
}

function setPinVisibility(button, tip, visible) {
    tip.hidden = !visible;
    if (visible) positionPin(button, tip);
}

export function setupPins(host, signal) {
    for (const button of host.querySelectorAll('.pin')) {
        const tip = button.nextElementSibling;
        const show = setPinVisibility.bind(null, button, tip, true);
        const hide = setPinVisibility.bind(null, button, tip, false);
        const position = positionPin.bind(null, button, tip);
        button.onfocus = show;
        button.onclick = show;
        button.onblur = hide;
        button.onmouseenter = show;
        button.onmouseleave = () => { if (!button.matches(':focus')) hide(); };
        document.addEventListener('keydown', event => { if (event.key === 'Escape') hide(); }, { signal });
        document.addEventListener('pointerdown', event => {
            if (!button.contains(event.target)) hide();
        }, { signal });
        window.addEventListener('scroll', position, { signal, capture: true });
        window.addEventListener('resize', position, { signal });
    }
}

function expander(body, count) {
    const cell = body.insertRow().insertCell();
    cell.className = 'expand';
    cell.colSpan = 3;
    const button = document.createElement('button');
    button.type = 'button';
    button.className = 'btn btn-sm';
    cell.append(button);
    function toggle(open) {
        button.setAttribute('aria-expanded', String(open));
        const noun = count === 1 ? ' more version' : ' more versions';
        button.textContent = open ? 'Hide intermediate versions' : 'Show ' + count + noun;
        for (const row of body.querySelectorAll('[data-middle]')) row.hidden = !open;
    }
    button.onclick = () => toggle(button.getAttribute('aria-expanded') !== 'true');
    toggle(false);
}

function light(cell, status, states) {
    const mark = document.createElement('b');
    mark.className = 'light';
    mark.setAttribute('role', 'img');
    const tested = Object.hasOwn(symbols, status);
    if (tested) mark.classList.add(status);
    mark.textContent = tested ? symbols[status] : '—';
    mark.title = tested ? states[status] : 'Untested';
    mark.setAttribute('aria-label', mark.title);
    cell.append(mark);
}

export function canarySummary(host, data, states) {
    for (const panel of host.querySelectorAll('[data-dependency]')) {
        const name = panel.dataset.dependency;
        const pdfium = name === 'PDFium';
        const rows = pdfium ? data.pdfium : data.skia;
        const pinned = pdfium ? data.packages.Pdfium : data.packages.Skia;
        panel.querySelector('[data-core]').textContent = data.packages.Core;
        panel.querySelector('[data-parallel]').textContent = data.packages.Parallel ?? '—';
        const slot = panel.querySelector('.pin-slot');
        const tip = slot.querySelector('[role=tooltip]');
        tip.hidden = true;
        tip.textContent = 'When you install PDFtoImage ' + data.packages.Core + ', NuGet adds ' +
            name + ' ' + pinned + ' as a transitive dependency by default.';
        panel.append(slot);
        slot.hidden = true;
        renderVersions(panel, rows, pinned, slot, states);
    }
}

function renderVersions(panel, rows, pinned, slot, states) {
    const body = panel.querySelector('tbody');
    body.replaceChildren();
    for (const [i, row] of rows.entries()) {
        if (i === 4 && rows.length > 8) expander(body, rows.length - 8);
        const tr = body.insertRow();
        if (i >= 4 && i < rows.length - 4) {
            tr.dataset.middle = '';
            tr.hidden = true;
        }
        const th = document.createElement('th');
        th.scope = 'row';
        th.textContent = row.version;
        tr.append(th);
        if (row.version === pinned) {
            th.append(' ', slot);
            slot.hidden = false;
        }
        light(tr.insertCell(), row.core, states);
        light(tr.insertCell(), row.parallel, states);
    }
}

function buildLabel(point, source) {
    if (source === 'master') return point.date.slice(0, 10) + ' · ' + point.sha.slice(0, 7);
    const v = point.versions;
    return 'PDFtoImage ' + v.Core + (v.Parallel ? ' · Parallel ' + v.Parallel : '');
}

function tooltip(points, modes, names, source, metricKey, countKey, unit) {
    const single = points.length === 1;
    const build = item => points[single ? 0 : item.dataIndex];
    return {
        title: items => items.length ? buildLabel(build(items[0]), source).split(' · ') : '',
        label(item) {
            const i = single ? item.dataIndex : item.datasetIndex;
            const metric = build(item).measurements[modes[i]];
            const count = metric[countKey];
            let label = names[i] + '  ' + item.formattedValue + ' ' + unit;
            if (count != null) {
                const suffix = count === 1 ? ' run' : ' runs';
                label += ' · ' + count + suffix;
            }
            return metricKey === 'peakBytes' && metric.limitedCoverage ? [label, 'Few memory samples'] : label;
        },
        afterBody(items) {
            if (!items.length) return [];
            const v = build(items[0]).versions;
            const info = ['PDFium ' + v.Pdfium, 'SkiaSharp ' + v.Skia];
            if (source === 'master') info.unshift(...buildLabel(build(items[0]), 'release').split(' · '));
            return info;
        }
    };
}

// With only one build the three series would overlap at the same x coordinate.
// Spread them across the axis and print the value directly above each marker.
const singleBuild = {
    id: 'singleBuild',
    afterDatasetsDraw(chart) {
        const { ctx } = chart;
        ctx.save();
        ctx.textAlign = 'center';
        ctx.font = '600 13px system-ui';
        ctx.fillStyle = chart.options.color;
        chart.getDatasetMeta(0).data.forEach((point, i) => {
            if (!point.skip) ctx.fillText(chart.data.datasets[0].data[i].toFixed(1), point.x, point.y - 13);
        });
        ctx.restore();
    }
};

const chartMetrics = {
    time: ['ms', 'timeRuns', 'ms'],
    memory: ['peakBytes', 'memoryRuns', 'MiB'],
    allocated: ['allocatedBytes', 'allocatedRuns', 'bytes/query'],
    retained: ['retainedBytes', 'retainedRuns', 'MiB']
};

function metricPlot(points, source, modes, names, chart, colors) {
    const [key, count, unit] = chartMetrics[chart];
    const value = (point, mode) => {
        const measurement = point.measurements[mode]?.[key];
        if (measurement == null) return null;
        return unit === 'MiB' ? measurement / 1048576 : measurement;
    };
    const single = points.length === 1;
    const datasets = single ? [{
        data: modes.map(mode => value(points[0], mode)), showLine: false,
        pointStyle: pointStyles, backgroundColor: colors, borderColor: colors, pointRadius: 5
    }] : modes.map((mode, i) => ({
        label: names[i], data: points.map(point => value(point, mode)),
        pointStyle: pointStyles[i], backgroundColor: colors[i], borderColor: colors[i], borderWidth: 2
    }));
    const ticks = points.map((p, i) => {
        if (source === 'master') return p.date.slice(0, 10);
        const core = p.versions.Core;
        const repeated = [points[i - 1], points[i + 1]].some(other => other?.versions.Core === core);
        return repeated && p.versions.Parallel ? [core, 'Parallel ' + p.versions.Parallel] : core;
    });
    return {
        type: 'line', data: { labels: single ? names : ticks, datasets },
        callbacks: tooltip(points, modes, names, source, key, count, unit),
        single, plugins: single ? [singleBuild] : []
    };
}

export function benchmarkSummary(host, series, modes, labels, plot) {
    const names = modes.map(mode => labels[mode] ?? mode);
    const dark = document.documentElement.dataset.bsTheme === 'dark';
    const colors = dark ? ['#5dd4a8', '#81baff', '#d2a4ff'] : ['#13815a', '#2669bb', '#8743b8'];
    for (const section of host.querySelectorAll('[data-source]')) {
        const source = section.dataset.source;
        const points = series[source];
        section.classList.toggle('single', points.length === 1);
        section.querySelector('[data-period]').textContent = points.length === 1
            ? buildLabel(points[0], source) : '';
        for (const canvas of section.querySelectorAll('canvas')) {
            const chart = canvas.dataset.chart;
            const config = metricPlot(points, source, modes, names, chart, colors);
            const empty = !config.data.datasets.some(set => set.data.some(Number.isFinite));
            canvas.closest('.panel').hidden = empty && (chart === 'allocated' || chart === 'retained');
            canvas.parentElement.hidden = empty;
            canvas.parentElement.nextElementSibling.hidden = !empty;
            if (!empty) plot(canvas, config);
        }
    }
}
