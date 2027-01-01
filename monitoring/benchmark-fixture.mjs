import { fileURLToPath } from 'node:url';

export const documentPageCount = 96;
export const documentDpi = 144;
export const document = {
    pdf: fileURLToPath(new URL('./fixtures/mixed-document.pdf', import.meta.url)),
    expected: fileURLToPath(new URL('./fixtures/mixed-document-sizes.txt', import.meta.url))
};
