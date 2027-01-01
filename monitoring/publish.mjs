import { appendFileSync, copyFileSync, existsSync, mkdirSync, readdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { overview } from './overview.mjs';

const [kind, mode] = process.argv.slice(2);
if (kind !== 'canary' && kind !== 'benchmark') throw new Error('Unknown monitoring workflow');
if (mode !== undefined && mode !== 'init') throw new Error('Expected only the optional init mode');
const directory = 'history';
const canary = kind === 'canary';
const comparison = process.env.MONITOR_PUBLICATION === 'comparison';
if (canary && comparison) throw new Error('Comparison publication requires Benchmark');
const statuses = new Set(['green', 'yellow', 'red']);
const colors = { green: '#167545', yellow: '#956200', red: '#b52830', waiting: '#526275' };

function read(path) {
    return JSON.parse(readFileSync(path, 'utf8'));
}

function write(file, value) {
    writeFileSync(join(directory, file), JSON.stringify(value) + '\n');
}

function copySchemas() {
    const source = fileURLToPath(new URL('./schemas', import.meta.url));
    const dest = join(directory, 'schemas');
    mkdirSync(dest, { recursive: true });
    for (const file of readdirSync(source).filter(name => name.endsWith('.schema.json')))
        copyFileSync(join(source, file), join(dest, file));
}

function badge(status, summary) {
    const title = canary ? 'Canary' : 'Benchmark';
    const left = canary ? 72 : 92;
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
    const platforms = ['Win32', 'Linux', 'macOS'];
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

function canaryStatus(results) {
    if (results.includes('red')) return 'red';
    if (results.includes('yellow')) return 'yellow';
    return 'green';
}

function updateCanaryReport(report, tested) {
    // A forced run can stop before it produces a row for each requested key.
    if (process.env.FORCE_RETEST === 'true' && report.errors.length) {
        for (const key of Object.keys(tested)) {
            if (key.startsWith(report.platform + '/')) delete tested[key];
        }
    }
    for (const row of report.rows) {
        if (!statuses.has(row.status) || !row.complete) row.status = 'red';
        if (!row.complete || row.cacheable === false) delete tested[row.key];
        else if (!row.reused) tested[row.key] = row;
    }
    report.status = report.errors.length ? 'red' : canaryStatus(report.rows.map(row => row.status));
}

function updateCanary(reports, current) {
    const tested = read(join(directory, 'tested.json'));
    for (const report of reports) updateCanaryReport(report, tested);
    if (current) write('tested.json', tested);
    const status = canaryStatus(reports.map(report => report.status));
    const label = { green: 'passed', yellow: 'bytes differ', red: 'failed' }[status];
    return { status, label };
}

function updateBaselines(report, index, id) {
    const { platform, arch, rows, archiveRows = [] } = report;
    index.baselines ??= {};
    index.baselines[platform] ??= {};
    const releases = index.baselines[platform];
    for (const row of rows) {
        if (row.error) continue;
        const tfm = row.runtime.tfm;
        if (row.label === 'master' && row.sha && arch) {
            index.masterBaselines ??= {};
            index.masterBaselines[platform] ??= {};
            const byArch = index.masterBaselines[platform];
            byArch[arch] ??= {};
            const run = report.runId && report.attempt ? report.runId + '-' + report.attempt : id;
            byArch[arch][tfm] = { sha: row.sha, run };
        }
        if (row.label !== 'release') continue;
        // A missing historical source must not prevent a valid package comparison.
        const failed = [...rows, ...archiveRows].some(r => r.runtime.tfm === tfm &&
            r.label !== 'master' && r.label !== 'master-previous' && r.error);
        if (!failed) releases[tfm] = row.versions;
    }
}

function updateBenchmark(reports, index, id) {
    let complete = 0;
    for (const report of reports) {
        if (report.errors.length) continue;
        if (index) updateBaselines(report, index, id);
        if ([...report.rows, ...report.archiveRows ?? []].every(r => !r.error)) complete++;
    }
    return { status: complete === 3 ? 'green' : 'red', label: `${complete}/3 platforms` };
}

function newerThan(id, other) {
    const [run, attempt] = id.split('-').map(BigInt);
    const [otherRun, otherAttempt] = other.split('-').map(BigInt);
    return run === otherRun ? attempt > otherAttempt : run > otherRun;
}

if (mode === 'init') {
    mkdirSync(directory, { recursive: true });
    if (existsSync(join(directory, 'index.json'))) throw new Error('Already initialized');
    const index = { schema: 1, kind, runs: [] };
    write('index.json', index);
    write('overview.json', overview(directory, index));
    copySchemas();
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
        // A retry of an older run belongs in history but must not replace live state.
        const position = index.runs.findIndex(entry => newerThan(id, entry.id));
        const offset = position < 0 ? index.runs.length : position;
        const latestRegular = index.runs.find(entry => entry.type !== 'comparison');
        const current = !comparison && (!latestRegular || newerThan(id, latestRegular.id));
        const liveIndex = current ? index : null;
        const { status, label } = canary ? updateCanary(reports, current) : updateBenchmark(reports, liveIndex, id);
        const date = new Date().toISOString();
        run = { id, date, status, sha: process.env.GITHUB_SHA };
        if (comparison) run.type = 'comparison';
        mkdirSync(join(directory, 'runs'), { recursive: true });
        write('runs/' + id + '.json', { ...run, kind, reports });
        index.runs.splice(offset, 0, run);
        write('index.json', index);
        if (current) badge(status, label + ' · ' + date.slice(0, 10));
    }
    write('overview.json', overview(directory, index));
    copySchemas();
    console.log(kind, run);
    if (process.env.GITHUB_OUTPUT) appendFileSync(process.env.GITHUB_OUTPUT, 'status=' + run.status + '\n');
}
