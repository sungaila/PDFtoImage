import { appendFileSync, existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';

const [kind, mode] = process.argv.slice(2);
if (kind !== 'canary' && kind !== 'benchmark') throw new Error('Unknown monitoring workflow');
if (mode !== undefined && mode !== 'init') throw new Error('Expected only the optional init mode');
const directory = 'history';
const canary = kind === 'canary';
const statuses = new Set(['green', 'yellow', 'red']);
const colors = { green: '#167545', yellow: '#956200', red: '#b52830', waiting: '#526275' };

function read(path) {
    return JSON.parse(readFileSync(path, 'utf8'));
}

function write(file, value) {
    writeFileSync(join(directory, file), JSON.stringify(value) + '\n');
}

function badge(status, summary) {
    const title = canary ? 'Canary · Windows' : 'Benchmark';
    const left = canary ? 128 : 92;
    const right = 18 + summary.length * 7;
    const width = left + right;
    const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="${width}" height="22" role="img" aria-label="${title}: ${summary}">
  <title>${title}: ${summary}</title>
  <path fill="#243441" d="M0 0h${left}v22H0z"/>
  <path fill="${colors[status]}" d="M${left} 0h${right}v22H${left}z"/>
  <g fill="#fff" text-anchor="middle" font-family="Verdana, sans-serif" font-size="11">
    <text x="${left / 2}" y="15">${title}</text>
    <text x="${left + right / 2}" y="15">${summary}</text>
  </g>
</svg>\n`;
    writeFileSync(join(directory, 'status.svg'), svg);
}

function collect() {
    const platforms = canary ? ['Win32'] : ['Win32', 'Linux', 'macOS'];
    return platforms.map(platform => {
        const path = join('reports', platform + '.json');
        try {
            const report = read(path);
            if (report.platform !== platform || !Array.isArray(report.rows) || !report.rows.length)
                throw new Error(report.errors?.join(', ') || 'No results');
            if (!report.finished) report.errors.push('The runner stopped before completing the matrix.');
            return report;
        } catch (error) {
            const message = error.code === 'ENOENT' ? 'Runner results unavailable.' : error.message;
            return { platform, rows: [], errors: [message] };
        }
    });
}

function updateCanary(reports) {
    const tested = read(join(directory, 'tested.json'));
    const rows = reports[0].rows;
    for (const row of rows) {
        if (!statuses.has(row.status) || !row.complete) row.status = 'red';
        if (row.complete && !row.reused) tested[row.key] = row;
    }
    write('tested.json', tested);
    let status = 'green';
    if (reports[0].errors.length || rows.some(r => r.status === 'red')) status = 'red';
    else if (rows.some(r => r.status === 'yellow')) status = 'yellow';
    const label = { green: 'passed', yellow: 'bytes differ', red: 'failed' }[status];
    const reused = rows.length && rows.every(r => r.reused);
    return { status, label: label + (reused ? ' · no new combination' : '') };
}

function updateBenchmark(reports, index) {
    index.baselines ??= {};
    let complete = 0;
    for (const { platform, errors, rows } of reports) {
        const baselines = index.baselines[platform] ??= {};
        for (const row of rows) {
            if (!errors.length && row.label === 'release' && !row.error) baselines[row.runtime.tfm] = row.versions;
        }
        if (!errors.length && rows.every(r => !r.error)) complete++;
    }
    return { status: complete === 3 ? 'green' : 'red', label: `${complete}/3 platforms` };
}

if (mode === 'init') {
    mkdirSync(directory, { recursive: true });
    if (existsSync(join(directory, 'index.json'))) throw new Error('Already initialized');
    write('index.json', { schema: 1, kind, runs: [] });
    if (canary) write('tested.json', {});
    badge('waiting', 'awaiting first run');
} else {
    const id = process.env.GITHUB_RUN_ID + '-' + process.env.GITHUB_RUN_ATTEMPT;
    if (!/^\d+-\d+$/.test(id)) throw new Error('Missing GitHub run ID or attempt');
    const index = read(join(directory, 'index.json'));
    if (index.kind !== kind || index.schema !== 1) throw new Error('Unexpected archive');
    let run = index.runs.find(r => r.id === id);
    if (!run) {
        const reports = collect();
        const { status, label } = canary ? updateCanary(reports) : updateBenchmark(reports, index);
        const date = new Date().toISOString();
        run = { id, date, status, sha: process.env.GITHUB_SHA };
        mkdirSync(join(directory, 'runs'), { recursive: true });
        write('runs/' + id + '.json', { ...run, reports });
        index.runs.unshift(run);
        write('index.json', index);
        badge(status, label + ' · ' + date.slice(0, 10));
    }
    console.log(kind, run);
    if (process.env.GITHUB_OUTPUT) appendFileSync(process.env.GITHUB_OUTPUT, 'status=' + run.status + '\n');
}
