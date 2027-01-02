using System;
using System.IO;
using System.Threading.Tasks;

namespace PDFtoImage.Internals
{
    internal static class StreamLifetime
    {
        internal static ValueTask Dispose(Stream stream, bool asynchronous)
        {
            if (asynchronous)
                return DisposeAsync(stream);

            stream.Dispose();
            return default;
        }

        internal static ValueTask DisposeAsync(Stream stream)
        {
#if NETSTANDARD2_0
            if (stream is IAsyncDisposable disposable)
                return disposable.DisposeAsync();

            stream.Dispose();
            return default;
#else
            return stream.DisposeAsync();
#endif
        }

        internal static async ValueTask DisposeAfterOperationAsync(Stream stream, Exception? operationFailure)
        {
            try
            {
                await DisposeAsync(stream).ConfigureAwait(false);
            }
            catch when (operationFailure != null)
            {
                // Preserve the operation failure if stream disposal also fails.
            }
        }

        internal static Stream GetFactoryOutput(Func<PdfPageOutputContext, Stream> outputStreamFactory, PdfPageOutputContext page, Stream? input)
        {
            var output = outputStreamFactory(page);
            if (output == null || ReferenceEquals(output, input))
                throw new ArgumentException("The factory must return a stream separate from the PDF input.", nameof(outputStreamFactory));

            return output;
        }
    }
}
