import { resolve } from 'node:path';

export function createCases(hash, { wikimedia, mixed }) {
    const social = resolve('src/Tests/Assets/SocialPreview.pdf');
    const forms = resolve('src/Tests/Assets/hundesteuer-anmeldung.pdf');
    const fixtures = new Map([social, forms, wikimedia, mixed].map(pdf => [pdf, hash(pdf)]));
    const cases = {};
    function add(id, pdf, group, groupLabel, label, options, args) {
        const version = ['tile', 'preview', 'background', 'control-preview', 'control-crop'].includes(args[0]) ? 2 : 1;
        cases[id] = {
            pdf, args: args.map(String),
            definition: { version, fixture: fixtures.get(pdf), group, groupLabel, label, parallel: false, warmup: true, ...options }
        };
    }

    for (const [width, height] of [[3000, 6000], [6000, 6000], [4103, 4051]]) {
        const size = width + 'x' + height;
        for (const tiling of [false, true]) {
            const id = tiling ? 'on' : 'off';
            add('tiles-' + size + '-' + id, social, 'tiling-' + size, 'Tiling · ' + size, 'Tiling ' + id,
                { pageIndex: 0, width, height, tiling }, ['tile', width, height, 0, tiling]);
        }
    }
    for (const dpi of [72, 96, 150, 200, 300, 600, 1200]) {
        for (const tiling of [false, true]) {
            const id = tiling ? 'on' : 'off';
            add('tiling-dpi-' + dpi + '-' + id, mixed, 'tiling-dpi', 'Tiling by DPI', 'Tiling ' + id,
                { dpi, pageIndex: 0, tiling }, ['tile', 0, 0, dpi, tiling]);
        }
    }

    for (const [name, pdf, pages, width, height] of [
        ['form', forms, 3, 595.56, 842.04], ['plain', wikimedia, 20, 419.528, 595.276]
    ]) {
        for (const [operation, label] of [['count', 'Page count'], ['size', 'First page size'], ['sizes', 'All page sizes']]) {
            add(name + '-' + operation, pdf, 'metadata-' + name, 'Metadata · ' + name, label,
                { pages, queries: 50, operation }, ['metadata', operation, pages, width, height, 50]);
        }
        for (const formFill of [false, true]) {
            const id = formFill ? 'on' : 'off';
            add(name + '-preview-' + id, pdf, 'preview-' + name, 'Thumbnail · ' + name, 'Form fill ' + id,
                { pageIndex: 0, width: 200, height: 250, formFill }, ['preview', formFill]);
        }
    }
    for (const [label, alpha] of [['white', 255], ['transparent', 0], ['translucent', 127]]) {
        add('background-' + label, forms, 'background', 'Background', label,
            { pageIndex: 0, width: 2480, height: 3508, alpha }, ['background', alpha]);
    }

    add('control-preview', social, 'control-preview', 'Standard thumbnail', 'PDFtoImage',
        { pageIndex: 0, width: 320, aspectRatio: true }, ['control-preview']);
    add('control-crop', social, 'control-crop', 'Rotation and crop', 'PDFtoImage',
        { pageIndex: 0, dpi: 72, rotation: 90, bounds: '140,480,320,160' }, ['control-crop', 140, 480]);
    add('control-png', social, 'control-png', 'Serial PNG', 'PDFtoImage',
        { pageIndex: 0, width: 840, height: 420, format: 'PNG' }, ['control-png']);

    for (const [mode, label] of [['ipc', 'IPC'], ['mmf', 'Memory mapped file']]) {
        for (const [width, height] of [[840, 1190], [2480, 3508]]) {
            const size = width + 'x' + height;
            add('raw-' + size + '-' + mode, social, 'raw-' + size, 'Raw bitmap · ' + size, label,
                { parallel: true, workers: 1, pageIndex: 0, width, height, transfer: mode }, ['raw', mode, width, height, 1]);
        }
        add('raw-sequence-' + mode, social, 'raw-sequence', 'Eight raw bitmaps', label,
            { parallel: true, workers: 1, pageIndex: 0, pages: 8, width: 2480, height: 3508, transfer: mode },
            ['raw', mode, 2480, 3508, 8]);
    }
    for (const [input, label] of [['reuse', 'FileStream · reuse'], ['copy', 'FileStream · copy'], ['memory', 'MemoryStream']]) {
        add('file-' + input, wikimedia, 'file', 'Memory mapped input', label,
            { parallel: true, workers: 1, pages: 20, transfer: 'mmf', input, queries: 10 },
            ['input', 'mmf', input, 20, 10]);
    }
    for (const [input, label] of [['seekable', 'Known length'], ['unseekable', 'Unknown length']]) {
        add('stream-' + input, wikimedia, 'stream', 'IPC input length', label,
            { parallel: true, workers: 1, pages: 20, transfer: 'ipc', input, queries: 10 },
            ['input', 'ipc', input, 20, 10]);
    }
    for (const [order, label] of [['alternating', 'Alternating'], ['grouped', 'Grouped']]) {
        add('documents-' + order, forms, 'documents', 'Switching documents', label,
            { parallel: true, workers: 2, concurrency: 1, pages: 6, width: 125, height: 155, order,
                secondaryFixture: fixtures.get(wikimedia) },
            ['documents', resolve(wikimedia), order]);
    }
    return cases;
}
