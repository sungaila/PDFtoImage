import { appendFileSync, mkdirSync, writeFileSync } from 'node:fs';
import { setTimeout as delay } from 'node:timers/promises';

const kind = process.argv[2];
const canary = kind === 'canary';

async function json(url) {
    for (let attempt = 1; ; attempt++) {
        try {
            const response = await fetch(url, { signal: AbortSignal.timeout(30000) });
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

const plan = { kind, runtimes: [], versions: {}, errors: {} };
try {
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
} catch (error) {
    plan.errors.dotnet = error.message;
}

const packages = ['PDFtoImage', 'SkiaSharp', 'bblanchon.PDFium.Win32'];
if (!canary) packages.push('PDFtoImage.Parallel', 'bblanchon.PDFium.Linux', 'bblanchon.PDFium.macOS');
await Promise.all(packages.map(async id => {
    try {
        plan.versions[id] = await latest(id);
    } catch (error) {
        plan.errors[id] = error.message;
    }
}));

console.log(plan);
mkdirSync('monitoring/obj', { recursive: true });
writeFileSync('monitoring/obj/plan.json', JSON.stringify(plan));
if (process.env.GITHUB_OUTPUT) {
    const sdks = plan.runtimes.map(r => r.sdk).join('\n');
    appendFileSync(process.env.GITHUB_OUTPUT, 'plan=' + JSON.stringify(plan) + '\n');
    appendFileSync(process.env.GITHUB_OUTPUT, `sdks<<END\n${sdks}\nEND\n`);
}
