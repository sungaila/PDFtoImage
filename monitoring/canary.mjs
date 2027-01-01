import { createHash } from 'node:crypto';
import { copyFileSync, existsSync, readFileSync, rmSync } from 'node:fs';
import { basename, join, relative, resolve } from 'node:path';
import { document } from './benchmark-fixture.mjs';
import { artifact, available, build, execute, hash, history, plan, platform, read, report, runtimeList, save } from './common.mjs';
import { cacheKey, canReuse } from './canary-cache.mjs';
import { hasParallel, legacyParallel, sourceRoot } from './sources.mjs';

const cachePath = history + '/tested.json';
const tested = !artifact && process.env.FORCE_RETEST !== 'true' && existsSync(cachePath) ? read(cachePath) : {};
const script = resolve('monitoring/Canary/Run.ps1');
const testFiles = [...readFileSync('monitoring/Canary/Canary.csproj', 'utf8')
    .matchAll(/\$\(Tests\)(\w+\.cs)/g)].map(match => match[1]);
// Git index entries include staged test changes and are independent of checkout line endings.
const inputs = execute('git', ['ls-files', '--stage', '--', 'monitoring/Canary', 'monitoring/Consumer.props',
    'monitoring/benchmark-fixture.mjs', 'monitoring/fixtures',
    'monitoring/canary.mjs', 'monitoring/canary-cache.mjs', 'monitoring/common.mjs',
    'src/Tests/Assets', ...testFiles.map(file => 'src/Tests/' + file)]);
const suiteHash = createHash('sha256').update(inputs).digest('hex');

const nativeAssets = {
    Win32: { rid: 'win', pdfium: 'pdfium.dll', skia: 'libSkiaSharp.dll', skiaPackage: 'Win32' },
    Linux: { rid: 'linux', pdfium: 'libpdfium.so', skia: 'libSkiaSharp.so', skiaPackage: 'Linux.NoDependencies' },
    macOS: { rid: 'osx', pdfium: 'libpdfium.dylib', skia: 'libSkiaSharp.dylib', skiaPackage: 'macOS', skiaRid: 'osx' }
}[platform];
const pdfiumPackage = 'bblanchon.PDFium.' + platform;

function loadedLibraries(cwd, assets, versions, runtime) {
    const [framework, arch, ...paths] = readFileSync(join(cwd, 'loaded.txt'), 'utf8').trim().split(/\r?\n/);
    const expectedFramework = runtime.patch ? '.NET ' + runtime.patch : runtime.frameworkBuild;
    if (expectedFramework && framework !== expectedFramework) throw new Error('Unexpected runtime ' + framework);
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

function check(row, runtime, requested) {
    const { cwd, assets, resolved } = build('Canary', runtime, requested);
    if (resolved.Skia !== row.versions.Skia || resolved.Pdfium !== row.versions.Pdfium)
        throw new Error('The restored versions do not match the requested combination');
    const suite = requested.Parallel ? 'parallel' : 'golden';
    for (const file of ['loaded.txt', 'smoke.json', suite + '.json']) rmSync(join(cwd, file), { force: true });
    const args = ['-NoProfile', '-File', script];
    if (requested.Parallel) {
        copyFileSync(document.pdf, join(cwd, 'mixed-document.pdf'));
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
    const variants = artifact ? [['Requested combination', {}]] : [
        ['Package defaults', {}],
        ['Latest PDFium', { Pdfium }],
        ['Latest SkiaSharp', { Skia }],
        ['Latest PDFium and SkiaSharp', { Pdfium, Skia }]
    ];
    for (const [label, overrides] of variants) {
        const versions = { ...control, ...overrides };
        const key = cacheKey(report, runtime, versions, suiteHash);
        if (!unique.has(key)) unique.set(key, { key, versions, variants: [] });
        unique.get(key).variants.push(label);
    }
    return unique.values();
}

function requestedBuild(Parallel, root) {
    const requested = root
        ? { Source: 'master', SourceRoot: root, Parallel }
        : { Core: available(plan.versions.PDFtoImage), Parallel };
    if (artifact && plan.requests?.pdfium) requested.Pdfium = available(plan.versions[pdfiumPackage]);
    if (artifact && plan.requests?.skia) requested.Skia = available(plan.versions.SkiaSharp);
    return requested;
}

function measureCombination(row, runtime, control, requested) {
    try {
        const { Pdfium, Skia } = row.versions;
        const buildOptions = { ...requested };
        if (available(Pdfium) !== control.Pdfium) buildOptions.Pdfium = Pdfium;
        if (available(Skia) !== control.Skia) buildOptions.Skia = Skia;
        check(row, runtime, buildOptions);
    } catch (error) {
        row.error = error.message;
    }
}

function runSuite(runtime, Parallel, root) {
    let control;
    let requested;
    try {
        requested = requestedBuild(Parallel, root);
        control = build('Canary', runtime, requested, true).resolved;
    } catch (error) {
        const packageLabel = Parallel ? 'PDFtoImage.Parallel ' + Parallel : 'PDFtoImage';
        report.errors.push(packageLabel + ' · ' + runtime.tfm + ': ' + error.message);
        return;
    }

    const cacheable = !artifact && canReuse(report, runtime);
    for (const { key, versions, variants } of combinations(runtime, control)) {
        const previous = cacheable ? tested[key] : undefined;
        if (previous?.complete && previous.status === 'green') {
            report.rows.push({ ...previous, key, variants, reused: true });
            continue;
        }
        const row = { key, versions, variants, runtime, status: 'red', complete: false, cacheable,
            tested: new Date().toISOString(), image: report.image, revision: process.env.GITHUB_SHA,
            sha: plan.commits?.source };
        measureCombination(row, runtime, control, requested);
        report.rows.push(row);
        console.log(key, row.status, row.error ?? row.count);
        save();
    }
}

function identifyFramework() {
    const runtime = runtimeList.find(runtime => runtime.tfm === 'net481');
    if (!runtime) return;
    try {
        const version = execute('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command',
            '[System.Runtime.InteropServices.RuntimeInformation]::FrameworkDescription']);
        if (!/^\.NET Framework \d+(?:\.\d+)+$/.test(version)) throw new Error('Unrecognized framework build');
        runtime.frameworkBuild = version;
    } catch (error) {
        console.log('Framework build unavailable before testing: ' + error.message);
    }
}

try {
    report.sdk = execute('dotnet', ['--version']);
    identifyFramework();
    const sha = artifact && plan.commits?.source;
    const root = sha ? sourceRoot(sha) : undefined;
    let parallel = plan.versions['PDFtoImage.Parallel'];
    if (root) {
        parallel = hasParallel(root) && !legacyParallel(root) ? 'source' : undefined;
        if (!parallel) report.unavailable = ['The selected revision does not expose the APIs required by the Parallel Canary suite.'];
    }
    const latestModern = runtimeList.find(runtime => runtime.patch);
    if (latestModern && parallel) runSuite(latestModern, parallel, root);
    for (const runtime of runtimeList) runSuite(runtime, undefined, root);
} catch (error) {
    report.errors.push(error.message);
}
save(true);
