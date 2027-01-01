using PDFtoImage.Exceptions;
using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;

namespace PDFtoImage.Internals
{
    internal sealed class PdfFile : IDisposable
    {
        private IntPtr _document;
        private IntPtr _form;
        private bool _disposed;

        // PDFium retains the FPDF_FORMFILLINFO pointer until the form handle is closed.
        private IntPtr _formFillInfoPtr;
        private readonly int _id;
        private Stream? _stream;
        private readonly bool _disposeStream;

        // Keep the availability provider, its native FPDF_FILEACCESS storage and the
        // StreamManager registration alive until the document has been closed. Availability-backed
        // PDFium parsing may continue to use the file-access callbacks while the document is alive.
        private IntPtr _avail;
        private bool? _mayBeLinearized;
        private IntPtr _fileAccessState;

        public PdfFile(Stream stream, string? password, bool disposeStream)
        {
            _stream = stream ?? throw new ArgumentNullException(nameof(stream));
            _disposeStream = disposeStream;

            try
            {
                if (!_stream.CanRead)
                    throw new ArgumentException("The given stream does not support reading.", nameof(stream));

                if (!_stream.CanSeek)
                    throw new ArgumentException("The given stream does not support seeking.", nameof(stream));

                // Read Length only once. Besides validating the stream, this exact value is passed
                // to FPDF_FILEACCESS so custom streams cannot report a different length later.
                var length = _stream.Length;

                if (length > uint.MaxValue)
                {
#if BROWSER
                    throw new NotSupportedException("PDF streams larger than 4 GiB are not supported on WebAssembly.");
#elif !NET6_0_OR_GREATER
                    throw new NotSupportedException("PDF streams larger than 4 GiB are not supported by the legacy interop bindings used by this target framework.");
#else
                    if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                        throw new NotSupportedException("PDF streams larger than 4 GiB cannot be accessed on Windows. This is a technical limitation of PDFium's FPDF_FILEACCESS API.");

                    if (IntPtr.Size == 4)
                        throw new NotSupportedException("PDF streams larger than 4 GiB are not supported on 32-bit platforms.");
#endif
                }

                PdfLibrary.EnsureLoaded();

                _id = StreamManager.Register(stream);

                _avail = NativeMethods.Avail_Create(length, _id, out _fileAccessState);

                if (_avail == IntPtr.Zero)
                    throw new PdfUnknownException();

                // Give PDFium's availability parser one document pass before opening it.
                // PDFtoImage only exposes a complete seekable stream, so IsDataAvail always reports
                // requested ranges as present and download hints cannot cause additional data to
                // arrive. Keep GetDocument() as the conclusive open/error operation.
                _ = NativeMethods.Avail_IsDocAvail(_avail);

                _document = NativeMethods.Avail_GetDocument(_avail, password, out var error);

                if (_document == IntPtr.Zero)
                    throw PdfException.CreateException(error) ?? new PdfUnknownException();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private static unsafe (IntPtr form, IntPtr formFillInfoPtr) CreateFormEnvironment(IntPtr document)
        {
            var ffi = new NativeMethods.FPDF_FORMFILLINFO(1);

            var formFillInfoPtr = Marshal.AllocHGlobal(sizeof(NativeMethods.FPDF_FORMFILLINFO));

            try
            {
                *(NativeMethods.FPDF_FORMFILLINFO*)formFillInfoPtr = ffi;

                var form = NativeMethods.Doc_InitFormFillEnvironment(document, formFillInfoPtr);

                if (form == IntPtr.Zero)
                    throw new PdfUnknownException();

                return (form, formFillInfoPtr);
            }
            catch
            {
                Marshal.FreeHGlobal(formFillInfoPtr);
                throw;
            }
        }

        private static void DestroyFormEnvironment(ref IntPtr form, ref IntPtr formFillInfoPtr)
        {
            try
            {
                if (form != IntPtr.Zero)
                {
                    NativeMethods.Doc_ExitFormFillEnvironment(form);
                    form = IntPtr.Zero;
                }
            }
            finally
            {
                if (formFillInfoPtr != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(formFillInfoPtr);
                    formFillInfoPtr = IntPtr.Zero;
                }
            }
        }

        // The size lookup has already resolved this page. Keep it open for
        // the entire render, including all tiles and form drawing operations.
        internal PageData OpenPage(int pageNumber, bool renderFormFill)
        {
            ThrowIfDisposed();

            if (renderFormFill && _form == IntPtr.Zero)
            {
                _ = NativeMethods.Avail_IsFormAvail(_avail);
                (_form, _formFillInfoPtr) = CreateFormEnvironment(_document);
                NativeMethods.RemoveFormFieldHighlight(_form);
            }

            return new PageData(this, pageNumber, renderFormFill ? _form : IntPtr.Zero);
        }

        public int GetPageCount()
        {
            ThrowIfDisposed();

            return NativeMethods.GetPageCount(_document);
        }

        public SizeF GetPDFDocInfo(int pageNumber)
        {
            ThrowIfDisposed();

            // Linearized PDFs can require the hint tables even with a complete
            // stream. Other PDFs need no traversal of page resources for a size query.
            if (_mayBeLinearized ??= NativeMethods.Avail_MayBeLinearized(_avail))
                _ = NativeMethods.Avail_IsPageAvail(_avail, pageNumber);

            if (NativeMethods.GetPageSizeByIndex(_document, pageNumber, out double width, out double height))
                return new SizeF((float)width, (float)height);

            throw new PdfPageNotFoundException();
        }

        private IntPtr LoadPage(int pageNumber)
        {
            var page = NativeMethods.LoadPage(_document, pageNumber, out var error);
            if (page != IntPtr.Zero)
                return page;

            throw PdfException.CreateException(error) ?? new PdfUnknownException();
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            Cleanup();
        }

        private void Cleanup()
        {
            try
            {
                DestroyFormEnvironment(ref _form, ref _formFillInfoPtr);
            }
            finally
            {
                try
                {
                    if (_document != IntPtr.Zero)
                    {
                        NativeMethods.CloseDocument(_document);
                        _document = IntPtr.Zero;
                    }
                }
                finally
                {
                    try
                    {
                        // The document uses the availability provider's file-access callbacks.
                        // Close the document first, then destroy the provider, and only then release
                        // the unmanaged FPDF_FILEACCESS storage passed to FPDFAvail_Create().
                        if (_avail != IntPtr.Zero || _fileAccessState != IntPtr.Zero)
                        {
                            NativeMethods.Avail_Destroy(_avail, _fileAccessState);
                            _avail = IntPtr.Zero;
                            _fileAccessState = IntPtr.Zero;
                        }
                    }
                    finally
                    {
                        StreamManager.Unregister(_id);

                        var stream = _stream;
                        _stream = null;
                        if (_disposeStream)
                            stream?.Dispose();
                    }
                }
            }
        }

        private void ThrowIfDisposed()
        {
#if NET6_0_OR_GREATER
            ObjectDisposedException.ThrowIf(_disposed, this);
#else
            if (_disposed)
                throw new ObjectDisposedException(nameof(PdfFile));
#endif
        }

        internal sealed class PageData : IDisposable
        {
            private readonly IntPtr _form;
            private IntPtr _page;

            internal PageData(PdfFile file, int pageNumber, IntPtr form)
            {
                _page = file.LoadPage(pageNumber);
                _form = form;

                try
                {
                    if (_form != IntPtr.Zero)
                        NativeMethods.OnAfterLoadPage(_page, _form);
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            internal void Render(IntPtr bitmap, (int X, int Y, int Width, int Height) bounds, PdfRotation rotate, NativeMethods.FPDFRenderFlags flags)
            {
                NativeMethods.RenderPageBitmap(bitmap, _page, bounds.X, bounds.Y, bounds.Width, bounds.Height, (int)rotate, flags);

                if (_form != IntPtr.Zero)
                    NativeMethods.FFLDraw(_form, bitmap, _page, bounds.X, bounds.Y, bounds.Width, bounds.Height, (int)rotate, flags);
            }

            public void Dispose()
            {
                var page = _page;
                _page = IntPtr.Zero;

                if (page == IntPtr.Zero)
                    return;

                try
                {
                    if (_form != IntPtr.Zero)
                        NativeMethods.Form_OnBeforeClosePage(page, _form);
                }
                finally
                {
                    NativeMethods.ClosePage(page);
                }
            }
        }
    }
}