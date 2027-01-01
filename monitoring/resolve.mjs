import { appendFileSync, mkdirSync, writeFileSync } from 'node:fs';
import { setTimeout as delay } from 'node:timers/promises';

const kind = process.argv[2];
const canary = kind === 'canary';

async function json(url, headers) {
    for (let attempt = 1; ; attempt++) {
        try {
            const response = await fetch(url, { headers, signal: AbortSignal.timeout(30000) });
            if (!response.ok) throw new Error(`${response.status} for ${url}`);
            return await response.json();
        } catch (error) {
            if (attempt === 3) throw error;
            await delay(attempt * 2000);
        }
    }
}

// NuGet registration pages and their leaves are ordered by version. The flat
// container also contains unlisted packages, which must not become candidates.
async function latest(id) {
    const index = await json(`https://api.nuget.org/v3/registration5-gz-semver2/${id.toLowerCase()}/index.json`);
    for (const page of index.items.reverse()) {
        const entries = page.items ?? (await json(page['@id'])).items;
        for (const { catalogEntry } of entries.reverse()) {
            if (catalogEntry.listed && !catalogEntry.version.includes('-'))
                return catalogEntry.version;
        }
    }
    throw new Error('No listed stable version for ' + id);
}

const requests = {
    pdfium: process.env.MONITOR_PDFIUM?.trim() || undefined,
    skia: process.env.MONITOR_SKIA?.trim() || undefined,
    source: process.env.MONITOR_SOURCE?.trim() || undefined,
    comparison: process.env.MONITOR_COMPARISON?.trim() || undefined
};
const publish = process.env.MONITOR_PUBLISH === 'true';
const publishComparison = process.env.MONITOR_PUBLISH_COMPARISON === 'true';
const scheduled = process.env.GITHUB_EVENT_NAME === 'schedule';
const plan = {
    kind, mode: 'artifact', requests, commits: {}, runtimes: [], versions: {}, errors: {},
    revision: process.env.GITHUB_SHA, runId: process.env.GITHUB_RUN_ID, attempt: process.env.GITHUB_RUN_ATTEMPT
};
const semver = /^\d+(?:\.\d+){1,3}(?:-[\da-z-]+(?:\.[\da-z-]+)*)?(?:\+[\da-z-]+(?:\.[\da-z-]+)*)?$/i;

async function exact(id, version) {
    const url = 'https://api.nuget.org/v3-flatcontainer/' + id.toLowerCase() + '/index.json';
    const { versions } = await json(url);
    // NuGet's flat container omits build metadata and normalizes numeric components.
    const [numbers, prerelease] = version.split('+')[0].split(/-(.*)/);
    const parts = numbers.split('.').map(part => part.replace(/^0+(?=\d)/, ''));
    if (parts.length === 4 && parts[3] === '0') parts.pop();
    if (parts.length === 2) parts.push('0');
    const normalized = parts.join('.') + (prerelease ? '-' + prerelease.toLowerCase() : '');
    if (!versions.includes(normalized)) throw new Error(id + ' ' + version + ' is unavailable on NuGet');
    return normalized;
}

async function commit(ref) {
    const sha = /^[0-9a-f]{7,40}$/i.test(ref);
    const name = ref.replace(/^(?:refs\/)?tags\//, '');
    if (!sha && !/^[\w.][\w./-]*$/.test(name)) throw new Error('Expected a commit SHA or tag');
    const target = sha ? ref : 'tags/' + name;
    const repository = process.env.GITHUB_REPOSITORY ?? 'sungaila/PDFtoImage';
    const headers = { Accept: 'application/vnd.github+json' };
    if (process.env.GH_TOKEN) headers.Authorization = 'Bearer ' + process.env.GH_TOKEN;
    const result = await json('https://api.github.com/repos/' + repository + '/commits/' + encodeURIComponent(target), headers);
    if (!/^[0-9a-f]{40}$/.test(result.sha)) throw new Error('Expected a resolved commit SHA');
    return result.sha;
}

async function resolveRuntimes() {
    const metadata = await json('https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json');
    const channels = metadata['releases-index'].filter(c =>
        c.product === '.NET' && ['active', 'maintenance'].includes(c['support-phase']))
        .sort((a, b) => Number(b['channel-version']) - Number(a['channel-version']));
    if (!channels.length) throw new Error('No supported .NET channel found');
    for (const channel of canary ? channels : channels.slice(0, 1)) {
        const sdk = channel['latest-sdk'];
        const patch = channel['latest-runtime'];
        if (![sdk, patch].every(v => /^\d+\.\d+\.\d+$/.test(v))) throw new Error('Invalid .NET metadata');
        plan.runtimes.push({ tfm: 'net' + channel['channel-version'], sdk, patch });
    }
}

async function record(key, action) {
    try { await action(); }
    catch (error) { plan.errors[key] = error.message; }
}

async function resolvePackages() {
    const packages = [];
    if (!requests.source) packages.push('PDFtoImage', 'PDFtoImage.Parallel');
    if (plan.mode === 'archive' || !canary || requests.skia) packages.push('SkiaSharp');
    if (plan.mode === 'archive' || !canary || requests.pdfium)
        packages.push(...['Win32', 'Linux', 'macOS'].map(p => 'bblanchon.PDFium.' + p));
    await Promise.all(packages.map(id => record(id, async () => {
        const requested = id === 'SkiaSharp' ? requests.skia : id.startsWith('bblanchon.PDFium.') && requests.pdfium;
        plan.versions[id] = requested ? await exact(id, requested) : await latest(id);
    })));
    if (plan.mode === 'artifact' && plan.versions.SkiaSharp) {
        await Promise.all(['Win32', 'Linux.NoDependencies', 'macOS'].map(suffix => {
            const id = 'SkiaSharp.NativeAssets.' + suffix;
            return record(id, async () => { plan.versions[id] = await exact(id, plan.versions.SkiaSharp); });
        }));
    }
}

async function resolvePlan() {
    if (publish && (Object.values(requests).some(Boolean) || process.env.GITHUB_REF !== 'refs/heads/master'))
        throw new Error('Publication requires master and no version or source overrides');
    if (requests.comparison && canary) throw new Error('A comparison ref requires Benchmark');
    if (publishComparison && (kind !== 'benchmark' || !requests.comparison || publish || scheduled ||
        process.env.GITHUB_EVENT_NAME !== 'workflow_dispatch' || process.env.GITHUB_REF !== 'refs/heads/master'))
        throw new Error('Comparison publication requires a manual Benchmark on master, a comparison ref and publish disabled');
    for (const version of [requests.pdfium, requests.skia]) {
        if (version && !semver.test(version)) throw new Error('Expected an exact NuGet version: ' + version);
    }
    if (scheduled || publish) plan.mode = 'archive';
    await Promise.all([
        record('dotnet', resolveRuntimes),
        resolvePackages(),
        ...['source', 'comparison'].filter(key => requests[key]).map(key =>
            record(key, async () => { plan.commits[key] = await commit(requests[key]); }))
    ]);
}

await record('inputs', resolvePlan);

console.log(plan);
mkdirSync('monitoring/obj', { recursive: true });
writeFileSync('monitoring/obj/plan.json', JSON.stringify(plan));
if (process.env.GITHUB_OUTPUT) {
    const sdks = plan.runtimes.map(r => r.sdk).join('\n');
    appendFileSync(process.env.GITHUB_OUTPUT, 'plan=' + JSON.stringify(plan) + '\n');
    appendFileSync(process.env.GITHUB_OUTPUT, `sdks<<END\n${sdks}\nEND\n`);
    appendFileSync(process.env.GITHUB_OUTPUT, 'mode=' + plan.mode + '\n');
    if (!plan.errors.inputs && (publishComparison || plan.mode === 'archive'))
        appendFileSync(process.env.GITHUB_OUTPUT, 'publication=' + (publishComparison ? 'comparison' : 'regular') + '\n');
}
if (plan.errors.inputs || plan.errors.source || plan.errors.comparison || (plan.mode === 'artifact' && plan.errors.dotnet))
    process.exitCode = 1;
