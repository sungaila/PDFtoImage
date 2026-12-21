import { mkdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';

export const documentPageCount = 96;
export const documentDpi = 144;
const formats = [[595, 842], [842, 595], [612, 792], [420, 595]];

// A deterministic PDF with alternating page formats, text, vector paths and a raster image.
// Keep this workload stable. If its content changes, the archived PDF hash starts a new series.
export function createDocumentFixture(directory) {
    mkdirSync(directory, { recursive: true });
    const objects = [null, Buffer.from('<< /Type /Catalog /Pages 2 0 R >>'), null];
    const add = body => objects.push(Buffer.from(body)) - 1;
    const addStream = (attributes, bytes) => add(Buffer.concat([
        Buffer.from('<< ' + attributes + ' /Length ' + bytes.length + ' >>\nstream\n'),
        bytes, Buffer.from('\nendstream')
    ]));
    const font = add('<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>');
    const imageWidth = 640;
    const imageHeight = 480;
    const raster = Buffer.alloc(imageWidth * imageHeight * 3);
    for (let y = 0; y < imageHeight; y++) {
        for (let x = 0; x < imageWidth; x++) {
            const offset = (y * imageWidth + x) * 3;
            raster[offset] = x + y;
            raster[offset + 1] = x ^ y;
            raster[offset + 2] = 2 * y + (x >> 2);
        }
    }
    const image = addStream('/Type /XObject /Subtype /Image /ColorSpace /DeviceRGB /BitsPerComponent 8 ' +
        '/Width ' + imageWidth + ' /Height ' + imageHeight, raster);
    const alpha = add('<< /Type /ExtGState /ca 0.6 >>');
    const pageRefs = [];
    const dimensions = [];

    for (let i = 0; i < documentPageCount; i++) {
        const [width, height] = formats[i % formats.length];
        dimensions.push(width + ' ' + height);
        const contents = ['q ' + (width - 72) + ' 0 0 240 36 42 cm /Photo Do Q', 'q /Alpha gs'];
        for (let shape = 0; shape < 480; shape++) {
            const x = 18 + (i * 73 + shape * 137) % (width - 94);
            const y = 18 + (i * 59 + shape * 79) % (height - 121);
            const red = (shape + i) % 10;
            const green = (shape * 7 + i) % 10;
            const blue = (shape * 3 + i * 7) % 10;
            contents.push('0.' + red + ' 0.' + green + ' 0.' + blue + ' rg',
                x + ' ' + y + ' m ' + (x + 80) + ' ' + (y + 6) + ' ' + (x + 14) + ' ' +
                (y + 88) + ' ' + (x + 12) + ' ' + (y + 62) + ' c h f');
        }
        contents.push('Q', 'BT /F1 14 Tf 0 0 0 rg 36 ' + (height - 42) + ' Td (Benchmark document - page ' + (i + 1) + ') Tj ET');
        const stream = addStream('', Buffer.from(contents.join('\n')));
        const page = add('<< /Type /Page /Parent 2 0 R /MediaBox [0 0 ' + width + ' ' + height +
            '] /Resources << /Font << /F1 ' + font + ' 0 R >> /XObject << /Photo ' + image +
            ' 0 R >> /ExtGState << /Alpha ' + alpha + ' 0 R >> >> /Contents ' + stream + ' 0 R >>');
        pageRefs.push(page + ' 0 R');
    }
    objects[2] = Buffer.from('<< /Type /Pages /Count ' + pageRefs.length + ' /Kids [' + pageRefs.join(' ') + '] >>');

    const chunks = [Buffer.from('%PDF-1.4\n')];
    const offsets = ['0000000000 65535 f '];
    let offset = chunks[0].length;
    for (let id = 1; id < objects.length; id++) {
        offsets.push(String(offset).padStart(10, '0') + ' 00000 n ');
        const chunk = Buffer.concat([Buffer.from(id + ' 0 obj\n'), objects[id], Buffer.from('\nendobj\n')]);
        chunks.push(chunk);
        offset += chunk.length;
    }
    chunks.push(Buffer.from('xref\n0 ' + objects.length + '\n' + offsets.join('\n') + '\ntrailer\n<< /Size ' +
        objects.length + ' /Root 1 0 R >>\nstartxref\n' + offset + '\n%%EOF\n'));
    const pdf = join(directory, 'mixed-document.pdf');
    const expected = join(directory, 'mixed-document-sizes.txt');
    writeFileSync(pdf, Buffer.concat(chunks));
    writeFileSync(expected, dimensions.join('\n') + '\n');
    return { pdf, expected };
}
