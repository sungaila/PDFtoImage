using System;
using System.IO;

namespace PDFtoImage.Internals
{
    // Used for memory that is not backed by an accessible array.
    internal sealed class PdfMemoryStream(ReadOnlyMemory<byte> memory) : Stream
    {
        private ReadOnlyMemory<byte> _memory = memory;
        private long _position;
        private bool _disposed;

        public override bool CanRead => !_disposed;
        public override bool CanSeek => !_disposed;
        public override bool CanWrite => false;
        public override long Length
        {
            get
            {
                ThrowIfDisposed();
                return _memory.Length;
            }
        }

        public override long Position
        {
            get
            {
                ThrowIfDisposed();
                return _position;
            }
            set
            {
                ThrowIfDisposed();
                if (value < 0)
                    throw new ArgumentOutOfRangeException(nameof(value));

                _position = value;
            }
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadCore(new Span<byte>(buffer, offset, count));

#if !NETSTANDARD2_0
        public override int Read(Span<byte> buffer) => ReadCore(buffer);
#endif

        private int ReadCore(Span<byte> buffer)
        {
            ThrowIfDisposed();
            if (_position >= _memory.Length)
                return 0;

            var count = Math.Min(buffer.Length, _memory.Length - (int)_position);
            _memory.Span.Slice((int)_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            Position = checked(offset + (origin switch
            {
                SeekOrigin.Begin => 0,
                SeekOrigin.Current => Position,
                SeekOrigin.End => Length,
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            }));
            return Position;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            _disposed = true;
            _memory = default;
            base.Dispose(disposing);
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(PdfMemoryStream));
        }
    }
}
