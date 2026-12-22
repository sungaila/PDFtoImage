export function cacheKey(report, runtime, versions, suiteHash) {
    const { platform, arch, image, imageOs, sdk } = report;
    const { tfm, patch, frameworkBuild } = runtime;
    const { Core, Parallel, Skia, Pdfium } = versions;
    // Keep the platform prefix for invalidation after an incomplete forced run.
    return [platform, 'v2', arch, tfm, patch ?? frameworkBuild ?? 'unknown-runtime',
        sdk ?? '', imageOs ?? '', image ?? 'unknown-image', Core, Parallel ?? '', Skia, Pdfium, suiteHash]
        .map(encodeURIComponent).join('/');
}

export function canReuse(report, runtime) {
    return Boolean(report.image && (runtime.patch || runtime.frameworkBuild));
}
