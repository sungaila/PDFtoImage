import { createHash } from 'node:crypto';
import { existsSync, readFileSync, rmSync } from 'node:fs';
import { basename, join, relative, resolve } from 'node:path';
import { createDocumentFixture } from './benchmark-fixture.mjs';
import { available, build, execute, hash, history, plan, platform, read, report, runtimeList, save } from './common.mjs';

const cachePath = history + '/tested.json';
const tested = process.env.FORCE_RETEST !== 'true' && existsSync(cachePath) ? read(cachePath) : {};
const script = resolve('monitoring/Canary/Run.ps1');
const testFiles = [...readFileSync('monitoring/Canary/Canary.csproj', 'utf8')
    .matchAll(/\$\(Tests\)(\w+\.cs)/g)].map(match => match[1]);
// Git index entries include staged test changes and are independent of checkout line endings.
const inputs = execute('git', ['ls-files', '--stage', '--', 'monitoring/Canary', 'monitoring/Consumer.props',
    'monitoring/benchmark-fixture.mjs',
    'monitoring/canary.mjs', 'monitoring/common.mjs', 'src/Tests/Assets', ...testFiles.map(file => 'src/Tests/' + file)]);
const suiteHash = createHash('sha256').update(inputs).digest('hex');

const nativeAssets = {
    Win32: { rid: 'win', pdfium: 'pdfium.dll', skia: 'libSkiaSharp.dll', skiaPackage: 'Win32' },
    Linux: { rid: 'linux', pdfium: 'libpdfium.so', skia: 'libSkiaSharp.so', skiaPackage: 'Linux.NoDependencies' },
    macOS: { rid: 'osx', pdfium: 'libpdfium.dylib', skia: 'libSkiaSharp.dylib', skiaPackage: 'macOS', skiaRid: 'osx' }
}[platform];
const pdfiumPackage = 'bblanchon.PDFium.' + platform;

function loadedLibraries(cwd, assets, versions, runtime) {
    const [framework, arch, ...paths] = readFileSync(join(cwd, 'loaded.txt'), 'utf8').trim().split(/\r?\n/);
    if (runtime.patch && framework !== '.NET ' + runtime.patch) throw new Error('Unexpected runtime ' + framework);
    if (arch?.toLowerCase() !== report.arch) throw new Error('Unexpected test process architecture ' + arch);
    const rid = nativeAssets.rid + '-' + report.arch;
    const native = {};
    for (const [file, packageId, version, rids] of [
        [nativeAssets.pdfium, pdfiumPackage, versions.Pdfium, [rid]],
        [nativeAssets.skia, 'SkiaSharp.NativeAssets.' + nativeAssets.skiaPackage, versions.Skia,
            nativeAssets.skiaRid ? [rid, nativeAssets.skiaRid] : [rid]]
    ]) {
        const [path, duplicate] = [...new Set(paths.filter(p => basename(p).toLowerCase() === file.toLowerCase()))];
        const library = assets.libraries[packageId + '/' + version];
        const expected = rids.flatMap(assetRid => Object.keys(assets.packageFolders).map(dir =>
            join(dir, library.path, 'runtimes', assetRid, 'native', file))).find(existsSync);
        if (!path || duplicate || !expected) throw new Error('Unexpected loaded library ' + file);
        const sha256 = hash(path);
        if (sha256 !== hash(expected)) throw new Error('Unexpected loaded library ' + file);
        native[file] = { path: relative(cwd, path), sha256 };
    }
    return { framework, arch, native };
}

function check(row, runtime, control) {
    const requested = { Core: control.Core, Parallel: control.Parallel };
    if (row.versions.Pdfium !== control.Pdfium) requested.Pdfium = row.versions.Pdfium;
    if (row.versions.Skia !== control.Skia) requested.Skia = row.versions.Skia;
    const { cwd, assets, resolved } = build('Canary', runtime, requested);
    if (resolved.Skia !== row.versions.Skia || resolved.Pdfium !== row.versions.Pdfium)
        throw new Error('The restored versions do not match the requested combination');
    const suite = control.Parallel ? 'parallel' : 'golden';
    for (const file of ['loaded.txt', 'smoke.json', suite + '.json']) rmSync(join(cwd, file), { force: true });
    const args = ['-NoProfile', '-File', script];
    if (control.Parallel) {
        createDocumentFixture(cwd);
        args.push('-ParallelOnly');
    }
    execute('pwsh', args, cwd);
    const smoke = read(join(cwd, 'smoke.json'));
    const results = read(join(cwd, suite + '.json'));
    row.count = smoke.count + results.count;
    row.failures = [...smoke.failures, ...results.failures];
    if (!smoke.failures.length) Object.assign(row, loadedLibraries(cwd, assets, row.versions, runtime));
    row.status = 'green';
    if (row.failures.length) row.status = row.failures.every(f => f.encodingOnly) ? 'yellow' : 'red';
    row.complete = row.failures.every(f => f.outcome === 'Failed');
}

function combinations(runtime, control) {
    const unique = new Map();
    const Pdfium = plan.versions[pdfiumPackage];
    const Skia = plan.versions.SkiaSharp;
    for (const [label, overrides] of [
        ['Package defaults', {}],
        ['Latest PDFium', { Pdfium }],
        ['Latest SkiaSharp', { Skia }],
        ['Latest PDFium and SkiaSharp', { Pdfium, Skia }]
    ]) {
        const versions = { ...control, ...overrides };
        const keyParts = [platform, report.arch, runtime.tfm, versions.Core, versions.Skia, versions.Pdfium, suiteHash];
        if (versions.Parallel) keyParts.push(versions.Parallel);
        const key = keyParts.join('/');
        if (!unique.has(key)) unique.set(key, { key, versions, variants: [] });
        unique.get(key).variants.push(label);
    }
    return unique.values();
}

function runSuite(runtime, Parallel) {
    let control;
    try {
        const Core = available(plan.versions.PDFtoImage);
        control = build('Canary', runtime, { Core, Parallel }, true).resolved;
    } catch (error) {
        const packageLabel = Parallel ? 'PDFtoImage.Parallel ' + Parallel : 'PDFtoImage';
        report.errors.push(packageLabel + ' · ' + runtime.tfm + ': ' + error.message);
        return;
    }

    for (const { key, versions, variants } of combinations(runtime, control)) {
        const previous = tested[key];
        if (previous?.complete && previous.status === 'green') {
            report.rows.push({ ...previous, key, variants, reused: true });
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

const latestModern = runtimeList.find(runtime => runtime.patch);
const parallel = plan.versions['PDFtoImage.Parallel'];
if (latestModern && parallel) runSuite(latestModern, parallel);
for (const runtime of runtimeList) runSuite(runtime);
save(true);
