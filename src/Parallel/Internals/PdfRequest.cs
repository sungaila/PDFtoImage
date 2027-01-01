using System;
using System.IO;
using System.Threading;

namespace PDFtoImage.Parallel.Internals
{
    // Identity belongs to a conversion operation, not the mutable input array.
    // The same request is shared by all page jobs of one async enumeration.
    internal sealed class PdfRequest : IDisposable
    {
        // Workers only need the document identity and release flag. Keeping the request
        // itself alive would also retain its PDF bytes, password and file handle.
        internal sealed class DocumentState
        {
            internal Guid Id { get; } = Guid.NewGuid();
            internal bool Released { get; set; }
        }

        private readonly FileStream? _lifetime;

        private byte[]? _inputBuffer;

        private readonly Action<PdfRequest>? _onDispose;

        private readonly bool _deleteOnClose;

        private readonly bool _deleteFile;

        private readonly Lock _gate = new();

        private bool _disposed;

        private int _loaded;

        internal PdfRequest(byte[] bytes, string? password, ConversionLimits limits = default)
        {
            Bytes = bytes;
            Password = password;
            Limits = limits;
        }

        internal PdfRequest(byte[] buffer, int length, string? password, ConversionLimits limits)
        {
            _inputBuffer = buffer;
            Bytes = buffer.AsMemory(0, length);
            Password = password;
            Limits = limits;
        }

        internal PdfRequest(string filePath, FileStream lifetime, string? password, Action<PdfRequest>? onDispose = null, bool deleteOnClose = false, bool deleteFile = true, ConversionLimits limits = default)
        {
            FilePath = filePath;
            Password = password;
            _lifetime = lifetime;
            _onDispose = onDispose;
            _deleteOnClose = deleteOnClose;
            _deleteFile = deleteFile;
            Limits = limits;
        }

        internal DocumentState Document { get; } = new();

        internal Guid Id => Document.Id;

        internal ReadOnlyMemory<byte> Bytes { get; private set; }

        internal string? FilePath { get; }

        internal bool IsTemporaryFile => _deleteFile;

        internal string? Password { get; }

        internal ConversionLimits Limits { get; }

        internal bool HasLoadedDocument => Volatile.Read(ref _loaded) != 0;

        internal void MarkLoaded() => Volatile.Write(ref _loaded, 1);

        public void Dispose()
        {
            lock (_gate)
            {
                if (_inputBuffer != null)
                {
                    Bytes = default;
                    PdfInputReader.Return(_inputBuffer);
                    _inputBuffer = null;
                }

                if (FilePath == null || _disposed)
                    return;

                try
                {
                    _lifetime?.Dispose();
                }
                finally
                {
                    // Windows may still have a worker handle on a delete-pending file.
                    // DeleteOnClose already owns deletion; a second DeleteFile can fail.
                    if (_deleteFile && !_deleteOnClose)
                        File.Delete(FilePath);
                }

                // Keep failed deletions registered for a later cleanup attempt.
                _disposed = true;
                _onDispose?.Invoke(this);
            }
        }
    }
}