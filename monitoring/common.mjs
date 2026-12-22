import { execFileSync } from 'node:child_process';
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { createHash } from 'node:crypto';
import { cpus, release } from 'node:os';
import { resolve } from 'node:path';

export const read = path => JSON.parse(readFileSync(path, 'utf8'));
export const hash = path => createHash('sha256').update(readFileSync(path)).digest('hex');
export const platform = { win32: 'Win32', linux: 'Linux', darwin: 'macOS' }[process.platform];
export const plan = process.env.MONITOR_PLAN ? JSON.parse(process.env.MONITOR_PLAN) : read('monitoring/obj/plan.json');
if (plan.kind !== 'canary' && plan.kind !== 'benchmark') throw new Error('Unknown monitoring workflow');
export const artifact = plan.mode === 'artifact';
export const history = 'history';
export const index = !artifact && existsSync(history + '/index.json') ? read(history + '/index.json') : { runs: [] };
export const runtimeList = [...plan.runtimes];
if (platform === 'Win32') runtimeList.push({ tfm: 'net481' });

const errors = Object.entries(plan.errors).filter(([id]) =>
    !id.startsWith('bblanchon.PDFium.') || id === 'bblanchon.PDFium.' + platform);
export const report = {
    platform, image: process.env.ImageVersion?.trim() || undefined, imageOs: process.env.ImageOS,
    os: release(), arch: process.arch,
    cpu: cpus()[0]?.model, cores: cpus().length, errors: errors.map(([, message]) => message), rows: []
};
if (plan.mode) Object.assign(report, {
    kind: plan.kind, mode: plan.mode, requests: plan.requests, commits: plan.commits,
    runId: process.env.GITHUB_RUN_ID, attempt: process.env.GITHUB_RUN_ATTEMPT, revision: process.env.GITHUB_SHA
});
export function save(finished = false) {
    report.finished = finished;
    const directory = 'monitoring/obj/' + plan.kind;
    mkdirSync(directory, { recursive: true });
    writeFileSync(`${directory}/${platform}.json`, JSON.stringify(report));
    // On master the publisher evaluates all runners together, after archiving.
    // Locally and on other branches there is no publication job.
    if (finished && (artifact || process.env.GITHUB_REF !== 'refs/heads/master')) {
        const failed = report.rows.some(row => row.error || (plan.kind === 'canary' && (!row.complete || row.status !== 'green')))
            || report.archiveRows?.some(row => row.error);
        if (failed || report.errors.length || !report.rows.length) process.exitCode = 1;
    }
}

export function execute(file, args, cwd) {
    try {
        return execFileSync(file, args, {
            cwd, encoding: 'utf8', timeout: file === 'pwsh' ? 1200000 : 300000,
            windowsHide: true, maxBuffer: 8 * 1024 * 1024
        }).trim();
    } catch (error) {
        const details = (error.stdout || error.stderr || error.message).trim();
        console.error(details);
        throw new Error(details.slice(0, 600));
    }
}

export function build(name, runtime, versions, restoreOnly = false) {
    const project = 'monitoring/' + name;
    const folder = createHash('sha256').update(JSON.stringify(versions)).digest('hex').slice(0, 12);
    const args = [restoreOnly ? 'restore' : 'build', project, '-p:Configuration=Release',
        '-p:BuildDesktopOnly=true', '-p:MonitorOS=' + platform, '-p:MonitorFramework=' + runtime.tfm];
    args.push('-p:MonitorFolder=' + folder);
    if (runtime.patch) args.push('-p:MonitorPatch=' + runtime.patch);
    for (const [component, version] of Object.entries(versions)) {
        if (version) args.push(`-p:Monitor${component}=${version}`);
    }
    console.log(args.join(' '));
    execute('dotnet', args);
    const intermediate = name === 'Benchmark' ? 'obj/' + folder : 'obj';
    const assets = read(project + '/' + intermediate + '/project.assets.json');
    const graph = Object.fromEntries(Object.keys(assets.libraries).map(key => key.split('/')));
    const resolved = resolvePackages(graph, assets, versions);
    return { graph, resolved, assets, cwd: resolve(project, 'bin/Release', folder, runtime.tfm) };
}

function resolvePackages(graph, assets, versions) {
    const resolved = {
        Core: graph.PDFtoImage, Parallel: graph['PDFtoImage.Parallel'],
        Skia: graph.SkiaSharp, Pdfium: graph['bblanchon.PDFium.' + platform]
    };
    for (const [key, version] of Object.entries(resolved)) {
        if (key === 'Parallel' && !versions.Parallel) continue;
        if (!version || (versions[key] && versions[key] !== 'source' && versions[key].toLowerCase() !== version.toLowerCase()))
            throw new Error(`${key} resolved to ${version}, requested ${versions[key]}`);
    }
    const nativeSkia = platform === 'Linux' ? 'Linux.NoDependencies' : platform;
    if (graph['SkiaSharp.NativeAssets.' + nativeSkia] !== resolved.Skia)
        throw new Error('Managed and native SkiaSharp versions differ');
    if (!versions.Source && Object.values(assets.libraries).some(item => item.type === 'project'))
        throw new Error('A package consumer resolved a project reference');
    return resolved;
}

export function available(version) {
    if (!version) throw new Error('Required version unavailable in package manifest');
    return version;
}
