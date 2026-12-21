import { existsSync, readFileSync, rmSync } from 'node:fs';
import { join, relative, resolve } from 'node:path';
import { available, build, execute, hash, history, plan, read, report, runtimeList, save } from './common.mjs';

const cachePath = history + '/tested.json';
const tested = existsSync(cachePath) ? read(cachePath) : {};
const script = resolve('monitoring/Canary/Run.ps1');
const goldenClasses = [...readFileSync('monitoring/Canary/Canary.csproj', 'utf8')
    .matchAll(/\$\(Tests\)(\w+Tests)\.cs/g)].map(match => 'PDFtoImage.Tests.' + match[1]);

function loadedLibraries(cwd, assets, versions, runtime) {
    const [framework, arch, ...paths] = readFileSync(join(cwd, 'loaded.txt'), 'utf8').trim().split(/\r?\n/);
    if (runtime.patch && framework !== '.NET ' + runtime.patch) throw new Error('Unexpected runtime ' + framework);
    const native = {};
    for (const [file, packageId, version] of [
        ['pdfium.dll', 'bblanchon.PDFium.Win32', versions.Pdfium],
        ['libSkiaSharp.dll', 'SkiaSharp.NativeAssets.Win32', versions.Skia]
    ]) {
        const path = paths.find(p => p.toLowerCase().endsWith(file.toLowerCase()));
        const library = assets.libraries[packageId + '/' + version];
        const expected = Object.keys(assets.packageFolders).map(dir =>
            join(dir, library.path, 'runtimes', 'win-' + arch.toLowerCase(), 'native', file)).find(existsSync);
        if (!path || !expected || hash(path) !== hash(expected)) throw new Error('Unexpected loaded library ' + file);
        native[file] = { path: relative(cwd, path), sha256: hash(path) };
    }
    return { framework, arch, native };
}

function check(row, runtime, control) {
    const requested = { Core: control.Core };
    if (row.versions.Pdfium !== control.Pdfium) requested.Pdfium = row.versions.Pdfium;
    if (row.versions.Skia !== control.Skia) requested.Skia = row.versions.Skia;
    const { cwd, assets, resolved } = build('Canary', runtime, requested);
    if (resolved.Skia !== row.versions.Skia || resolved.Pdfium !== row.versions.Pdfium)
        throw new Error('The restored versions do not match the requested combination');
    for (const file of ['loaded.txt', 'smoke.json', 'golden.json']) rmSync(join(cwd, file), { force: true });
    execute('pwsh', ['-NoProfile', '-File', script], cwd);
    const smoke = read(join(cwd, 'smoke.json'));
    const golden = read(join(cwd, 'golden.json'));
    row.count = smoke.count + golden.count;
    row.failures = [...smoke.failures, ...golden.failures];
    if (smoke.count !== 1 || !goldenClasses.length || goldenClasses.some(c => !golden.classes.includes(c)))
        throw new Error('Incomplete golden or bitmap selection');
    if (!smoke.failures.length) Object.assign(row, loadedLibraries(cwd, assets, row.versions, runtime));
    row.status = 'green';
    if (row.failures.length) row.status = row.failures.every(f => f.encodingOnly) ? 'yellow' : 'red';
    row.complete = row.failures.every(f => f.outcome === 'Failed');
}

for (const runtime of runtimeList) {
    let control;
    try {
        const Core = available(plan.versions.PDFtoImage);
        control = build('Canary', runtime, { Core }, true).resolved;
    } catch (error) {
        report.errors.push(runtime.tfm + ': ' + error.message);
        continue;
    }

    const unique = new Map();
    for (const variant of ['Control', 'A', 'B', 'C']) {
        const versions = { ...control };
        if (variant === 'A' || variant === 'C') versions.Pdfium = plan.versions['bblanchon.PDFium.Win32'];
        if (variant === 'B' || variant === 'C') versions.Skia = plan.versions.SkiaSharp;
        const key = [runtime.tfm, versions.Core, versions.Skia, versions.Pdfium].join('/');
        if (!unique.has(key)) unique.set(key, { key, versions, variants: [] });
        unique.get(key).variants.push(variant);
    }

    for (const { key, versions, variants } of unique.values()) {
        const previous = tested[key];
        if (previous?.complete) {
            report.rows.push({ ...previous, variants, reused: true });
            continue;
        }
        const row = { key, versions, variants, runtime, status: 'red', complete: false,
            tested: new Date().toISOString(), image: report.image, revision: process.env.GITHUB_SHA };
        try {
            available(versions.Skia);
            available(versions.Pdfium);
            check(row, runtime, control);
        } catch (error) {
            row.error = error.message;
        }
        report.rows.push(row);
        console.log(key, row.status, row.error ?? row.count);
        save();
    }
}
save(true);
