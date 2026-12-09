using System;
#if NETSTANDARD2_0
using System.Runtime.InteropServices;
#endif

namespace PDFtoImage.Internals
{
    internal sealed class PdfLibrary : IDisposable
    {
#if NET9_0_OR_GREATER
        private static readonly System.Threading.Lock _syncRoot = new();
#else
        private static readonly object _syncRoot = new();
#endif
        private static PdfLibrary? _library;
#if NETSTANDARD2_0
        private static readonly bool _preloadPdfium =
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows) &&
            RuntimeInformation.FrameworkDescription.StartsWith(".NET Framework", StringComparison.Ordinal);
#endif

        private bool _initialized;

        public static void EnsureLoaded()
        {
            lock (_syncRoot)
            {
#if NETSTANDARD2_0
                // .NET Framework does not probe the architecture directories populated by the PDFium package.
                if (_library is null && _preloadPdfium)
                    LibraryLoader.LoadLocalLibrary<PdfDocument>("pdfium");
#endif
                _library ??= new PdfLibrary();
            }
        }

        private PdfLibrary()
        {
            NativeMethods.InitLibrary();
            _initialized = true;
        }

        // PDFium is shared by all AppDomains/load contexts.
        // Only an explicit shutdown, after all native objects have been closed, may destroy its global state.
        public void Dispose()
        {
            lock (_syncRoot)
            {
                if (!_initialized)
                    return;

                NativeMethods.DestroyLibrary();
                _initialized = false;

                if (ReferenceEquals(_library, this))
                    _library = null;
            }
        }
    }
}