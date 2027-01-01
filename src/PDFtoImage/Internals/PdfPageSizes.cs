using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;

namespace PDFtoImage.Internals
{
    /// <summary>
    /// The page sizes of a document, each measured the first time it is asked for.
    /// </summary>
    internal sealed class PdfPageSizes : IReadOnlyList<SizeF>
    {
        private readonly PdfFile _file;

        // A count or single-page request should not reserve space for every page.
        private int _firstIndex = -1;
        private SizeF _firstSize;
        private SizeF?[]? _measured;

#if NET9_0_OR_GREATER
        private readonly System.Threading.Lock _syncRoot = new();
#else
        private readonly object _syncRoot = new();
#endif

        public PdfPageSizes(PdfFile file, int count)
        {
            _file = file ?? throw new ArgumentNullException(nameof(file));

            if (count < 0)
                throw new ArgumentOutOfRangeException(nameof(count));

            Count = count;
        }

        public int Count { get; }

        public SizeF this[int index]
        {
            get
            {
                if (index < 0 || index >= Count)
                    throw new ArgumentOutOfRangeException(nameof(index));

                // SizeF? is a multi-field value type, so reads and writes to the cache are not
                // guaranteed to be atomic. Serialize lazy initialization to keep concurrent reads
                // deterministic; PDFium calls are serialized globally anyway.
                lock (_syncRoot)
                {
                    if (index == _firstIndex)
                        return _firstSize;

                    if (_firstIndex == -1)
                    {
                        _firstSize = _file.GetPDFDocInfo(index);
                        _firstIndex = index;
                        return _firstSize;
                    }

                    _measured ??= new SizeF?[Count];
                    var measured = _measured[index];
                    if (measured.HasValue)
                        return measured.Value;

                    var size = _file.GetPDFDocInfo(index);
                    _measured[index] = size;
                    return size;
                }
            }
        }

        public IEnumerator<SizeF> GetEnumerator()
        {
            for (int i = 0; i < Count; i++)
            {
                yield return this[i];
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}