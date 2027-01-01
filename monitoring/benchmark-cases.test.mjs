import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createHash } from 'node:crypto';
import { resolve } from 'node:path';
import { test } from 'node:test';
import { createCases } from './benchmark-cases.mjs';
import { document, documentPageCount } from './benchmark-fixture.mjs';

const hash = path => createHash('sha256').update(readFileSync(path)).digest('hex');

test('checked-in test document matches the historical fixture and its 96 page sizes', () => {
    assert.equal(hash(document.pdf), 'af4145bb849b7cd6453e3f694fb14f1a532d7234e06ccafbcd0e6d88763cbe14');
    const sizes = readFileSync(document.expected, 'utf8').trim().split(/\r?\n/);
    assert.equal(sizes.length, documentPageCount);
    assert.equal(sizes[0], '595 842');
});

test('the weekly catalog has 36 new Core and 13 new Parallel scenarios', () => {
    const cases = createCases(hash, { mixed: document.pdf, wikimedia: resolve('src/Tests/Assets/Wikimedia_Commons_web.pdf') });
    const definitions = Object.values(cases).map(entry => entry.definition);
    assert.equal(definitions.filter(entry => !entry.parallel).length, 36);
    assert.equal(definitions.filter(entry => entry.parallel).length, 13);
    for (const dpi of [72, 96, 150, 200, 300, 600, 1200]) {
        for (const tiling of [false, true]) {
            const id = 'tiling-dpi-' + dpi + (tiling ? '-on' : '-off');
            assert.deepEqual(cases[id].args, ['tile', '0', '0', String(dpi), String(tiling)]);
            assert.equal(cases[id].definition.fixture, hash(document.pdf));
            assert.equal(cases[id].definition.parallel, false);
        }
    }
});
