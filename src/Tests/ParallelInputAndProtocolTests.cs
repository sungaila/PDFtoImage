#if NET11_0_OR_GREATER
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PDFtoImage.Parallel;
using PDFtoImage.Parallel.Internals;
using SkiaSharp;
using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using static PDFtoImage.Tests.TestUtils;

namespace PDFtoImage.Tests
{
    [TestClass, DoNotParallelize]
    public sealed class ParallelInputAndProtocolTests : TestBase
    {
        private static readonly byte[] Pdf = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "..", "Assets", "SocialPreview.pdf"));

        private sealed class ChunkedInputStream : Stream
        {
            private readonly MemoryStream _inner;
            private readonly bool _seekable;
            private readonly Action? _afterRead;
            internal int ReadCalls;
            internal int ExtraLength;

            internal ChunkedInputStream(bool seekable, Action? afterRead = null)
            {
                _inner = new MemoryStream([0, 1, 2, .. Pdf], writable: false) { Position = 3 };
                _seekable = seekable;
                _afterRead = afterRead;
            }

            public override bool CanRead => _inner.CanRead;
            public override bool CanSeek => _seekable;
            public override bool CanWrite => false;
            public override long Length => _seekable ? _inner.Length + ExtraLength : throw new NotSupportedException();
            public override long Position { get => _inner.Position; set => _inner.Position = value; }
            public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
            public override void Flush() => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                ReadCalls++;
                // Simulate an input that does not observe cancellation itself.
                var count = await _inner.ReadAsync(buffer[..Math.Min(buffer.Length, 97)], CancellationToken.None);
                _afterRead?.Invoke();
                return count;
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                    _inner.Dispose();
                base.Dispose(disposing);
            }
        }

        [TestMethod]
        [DataRow(false, false)]
        [DataRow(false, true)]
        [DataRow(true, false)]
        [DataRow(true, true)]
        public async Task ShortReadsFromCurrentPositionPreservePdfAndOwnership(bool seekable, bool leaveOpen)
        {
            await using var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 1 });
            using var input = new ChunkedInputStream(seekable);
            var options = new RenderOptions(Dpi: 40);
            using var actual = await processor.ToImageAsync(input, leaveOpen: leaveOpen, options: options, cancellationToken: TestContext!.CancellationToken);
            using var expected = Conversion.ToImage(Pdf, options: options);
            AssertBitmapsEqual(expected, actual);
            Assert.IsGreaterThan(1, input.ReadCalls);
            Assert.AreEqual(leaveOpen, input.CanRead);
            if (leaveOpen)
                Assert.AreEqual(Pdf.Length + 3L, input.Position);
        }

        [TestMethod]
        [DataRow(false, false, false)]
        [DataRow(false, true, false)]
        [DataRow(true, false, false)]
        [DataRow(true, true, false)]
        [DataRow(false, false, true)]
        [DataRow(false, true, true)]
        [DataRow(true, false, true)]
        [DataRow(true, true, true)]
        public async Task CancelledReadsPreserveOwnership(bool seekable, bool leaveOpen, bool cancelBeforeRead)
        {
            await using var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 1 });
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext!.CancellationToken);
            using var input = new ChunkedInputStream(seekable, cancellation.Cancel);
            if (cancelBeforeRead)
                cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => processor.ToImageAsync(input, leaveOpen: leaveOpen, cancellationToken: cancellation.Token));
            Assert.AreEqual(leaveOpen, input.CanRead);
            Assert.IsEmpty(processor.WorkerProcessIds);
            Assert.AreEqual(cancelBeforeRead ? 0 : 1, input.ReadCalls);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TruncatedSeekableStreamFailsWithoutStartingWorker(bool leaveOpen)
        {
            await using var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 1 });
            using var input = new ChunkedInputStream(seekable: true) { ExtraLength = 1 };
            await Assert.ThrowsExactlyAsync<EndOfStreamException>(() => processor.ToImageAsync(input, leaveOpen: leaveOpen, cancellationToken: TestContext!.CancellationToken));
            Assert.AreEqual(leaveOpen, input.CanRead);
            Assert.IsEmpty(processor.WorkerProcessIds);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task OversizedSeekablePdfIsRejectedBeforeReadingOrStartingWorker(bool leaveOpen)
        {
            await using var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 1 });
            using var input = new ChunkedInputStream(seekable: true)
            {
                ExtraLength = checked(WorkerProtocol.GetMaximumPdfLength(null) - Pdf.Length + 1)
            };

            var error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                processor.ToImageAsync(input, leaveOpen: leaveOpen, cancellationToken: TestContext!.CancellationToken));

            Assert.Contains("maximum transferable size", error.Message);
            Assert.AreEqual(0, input.ReadCalls);
            Assert.AreEqual(leaveOpen, input.CanRead);
            Assert.IsEmpty(processor.WorkerProcessIds);
        }

        [TestMethod]
        [DataRow(true, false)]
        [DataRow(false, false)]
        [DataRow(false, true)]
        public async Task InputSnapshotContainsOnlyTheReadBytes(bool seekable, bool exactLimit)
        {
            using var input = new ChunkedInputStream(seekable);
            var limit = exactLimit ? Pdf.Length : Pdf.Length + 100;

            using var request = await PdfInputReader.ReadAsync(input, limit, TestContext!.CancellationToken);

            Assert.IsTrue(request.Bytes.Span.SequenceEqual(Pdf));
            Assert.AreEqual(Pdf.Length + 3L, input.Position);
            request.Dispose();
            Assert.IsTrue(request.Bytes.IsEmpty);
        }

        [TestMethod]
        public async Task UnknownLengthInputCanGrowAcrossMultipleBuffers()
        {
            var data = new byte[512 * 1024 + 123];
            new Random(42).NextBytes(data);
            using var input = new UnknownLengthStream(data);
            using var request = await PdfInputReader.ReadAsync(input, int.MaxValue, TestContext!.CancellationToken);

            var expected = (byte[])data.Clone();
            data[0] ^= 0xff;
            Assert.IsTrue(request.Bytes.Span.SequenceEqual(expected));
        }

        private sealed class UnknownLengthStream(byte[] data) : MemoryStream(data, writable: false)
        {
            public override bool CanSeek => false;
            public override long Length => throw new NotSupportedException();
        }

        [TestMethod]
        public async Task NonSeekablePdfLimitIsEnforcedWhileBuffering()
        {
            using var input = new ChunkedInputStream(seekable: false);
            var error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                PdfInputReader.ReadAsync(input, Pdf.Length - 1, TestContext!.CancellationToken));

            Assert.Contains("maximum transferable size", error.Message);
            Assert.IsGreaterThan(1, input.ReadCalls);
            Assert.IsTrue(input.CanRead);
        }

        private sealed class ReplayStream(byte[] requests, Stream responses) : MemoryStream(requests, writable: false)
        {
            public override bool CanWrite => true;

            public override void Flush() => responses.Flush();

            public override void Write(byte[] buffer, int offset, int count) => responses.Write(buffer, offset, count);

            public override void Write(ReadOnlySpan<byte> buffer) => responses.Write(buffer);

            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
                responses.WriteAsync(buffer, cancellationToken);
        }

        [TestMethod]
        [DataRow(ProcessorTransferMode.Ipc, false)]
        [DataRow(ProcessorTransferMode.Ipc, true)]
        [DataRow(ProcessorTransferMode.MemoryMappedFile, false)]
        [DataRow(ProcessorTransferMode.MemoryMappedFile, true)]
        public async Task CancellingMetadataDuringInputPreparationCleansUpBeforeWorkerStart(ProcessorTransferMode mode, bool seekable)
        {
            var directory = Directory.CreateTempSubdirectory("PDFtoImage.Tests.");

            try
            {
                await using var processor = new ParallelPdfProcessor(new ProcessorOptions { WorkerCount = 1, TransferMode = mode, TempDirectory = directory.FullName });
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext!.CancellationToken);
                using var pdf = new ChunkedInputStream(seekable, cancellation.Cancel);

                await Assert.ThrowsAsync<OperationCanceledException>(() => processor.GetPageSizesAsync(pdf, cancellationToken: cancellation.Token));
                Assert.IsFalse(pdf.CanRead);
                Assert.AreEqual(1, pdf.ReadCalls);
                Assert.IsEmpty(processor.WorkerProcessIds);
                Assert.IsEmpty(directory.GetFileSystemInfos());
            }
            finally
            {
                directory.Delete();
            }
        }

        private sealed class ReplyWorker(Stream stream) : WorkerConnection(stream);

        private static ReplyWorker WithResponse(byte[] response)
        {
            using var frame = new MemoryStream();

            WorkerProtocol.WriteMessage(frame, response);

            return new ReplyWorker(new ReplayStream(frame.ToArray(), Stream.Null));
        }

        [TestMethod]
        [DataRow(ProcessorTransferMode.Ipc)]
        [DataRow(ProcessorTransferMode.MemoryMappedFile)]
        public async Task InvalidBitmapResponsesInvalidateTheConnection(ProcessorTransferMode mode)
        {
            var directory = Directory.CreateTempSubdirectory("PDFtoImage.Tests.");
            var errorFrame = WorkerProtocol.CreateErrorResponse(new InvalidDataException("Invalid document."), ParallelConversionError.InvalidDocument);

            try
            {
                foreach (var response in new byte[][]
                {
                    [byte.MaxValue], [(byte)WorkerResponse.Error], errorFrame[..^1], [.. errorFrame, 0], [(byte)WorkerResponse.Success]
                })
                {
                    using var worker = WithResponse(response);
                    var error = await Assert.ThrowsExactlyAsync<ParallelConversionException>(() =>
                        worker.RenderPageAsync(0, default, mode, directory.FullName, TestContext!.CancellationToken));

                    Assert.AreEqual(ParallelConversionError.CommunicationFailed, error.Error);
                    Assert.IsNotNull(error.InnerException);
                    Assert.IsFalse(worker.IsReusable);
                    Assert.IsEmpty(directory.GetFileSystemInfos());
                }

                using var healthy = WithResponse(errorFrame);
                var remote = await Assert.ThrowsExactlyAsync<ParallelConversionException>(() =>
                    healthy.RenderPageAsync(0, default, mode, directory.FullName, TestContext!.CancellationToken));

                Assert.AreEqual(ParallelConversionError.InvalidDocument, remote.Error);
                Assert.AreEqual(typeof(InvalidDataException).FullName, remote.RemoteExceptionType);
                Assert.IsTrue(healthy.IsReusable);
                Assert.IsEmpty(directory.GetFileSystemInfos());
            }
            finally
            {
                directory.Delete();
            }
        }

        [TestMethod]
        [DataRow(1, 0)]
        [DataRow(1, 2)]
        [DataRow(int.MaxValue, int.MaxValue)]
        public async Task PageSizeListRequiresMatchingCountAndCompletePairs(int expected, int received)
        {
            var payload = WorkerProtocol.CreateMessage(writer =>
            {
                writer.Write((byte)WorkerResponse.Success);
                writer.Write(received);
                for (var index = 0; index < Math.Min(2, received); index++)
                {
                    writer.Write(10f);
                    writer.Write(20f);
                }
            });
            using var worker = WithResponse(payload);
            var error = await Assert.ThrowsExactlyAsync<ParallelConversionException>(() =>
                worker.GetPageSizesAsync(expected, TestContext!.CancellationToken));

            Assert.AreEqual(ParallelConversionError.CommunicationFailed, error.Error);
            Assert.IsInstanceOfType<InvalidDataException>(error.InnerException);
            Assert.IsFalse(worker.IsReusable);
        }

        [TestMethod]
        public async Task WorkerDistinguishesTruncatedLoadFromFileAccessAndChecksReopenedFileLength()
        {
            var path = Path.Combine(AppContext.BaseDirectory, "..", "Assets", "SocialPreview.pdf");
            using var commands = new MemoryStream();
            using var responses = new MemoryStream();

            WorkerProtocol.WriteMessage(commands, [(byte)WorkerCommand.LoadDocument]);
            foreach (var fileName in new[] { Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), path })
            {
                WorkerProtocol.WriteMessage(commands, WorkerProtocol.CreateMessage(writer =>
                {
                    writer.Write((byte)WorkerCommand.LoadDocumentFile);
                    WorkerProtocol.WriteNullableString(writer, null);
                    writer.Write(Guid.NewGuid().ToByteArray());
                    new ConversionLimits(Pdf.Length - 1, null, null, null).Write(writer);
                    writer.Write(fileName);
                }));
            }

            using var stream = new ReplayStream(commands.ToArray(), responses);
            var token = TestContext!.CancellationToken;

            Assert.AreEqual(0, WorkerHost.Run(stream));
            responses.Position = 0;
            await WorkerConnection.ReadHelloAsync(responses, token);
            foreach (var expected in new[]
            {
                ParallelConversionError.CommunicationFailed, ParallelConversionError.DocumentAccessFailed, ParallelConversionError.ResourceLimitExceeded
            })
            {
                using var reader = WorkerProtocol.CreateReader((await WorkerProtocol.ReadMessageAsync(responses, token))!);
                var error = Assert.ThrowsExactly<ParallelConversionException>(() => WorkerProtocol.ThrowIfError(reader));

                Assert.AreEqual(expected, error.Error);
            }
            Assert.AreEqual(responses.Length, responses.Position);
        }

        [TestMethod]
        public void FutureErrorCodesPreserveRemoteDiagnostics()
        {
            var frame = WorkerProtocol.CreateErrorResponse(new IOException("Future error."), (ParallelConversionError)int.MaxValue);
            using var reader = WorkerProtocol.CreateReader(frame);
            var error = Assert.ThrowsExactly<ParallelConversionException>(() => WorkerProtocol.ThrowIfError(reader));

            Assert.AreEqual(ParallelConversionError.Unknown, error.Error);
            Assert.AreEqual(typeof(IOException).FullName, error.RemoteExceptionType);
            Assert.Contains("Future error.", error.Message);
        }

        [TestMethod]
        [DataRow(1073741825, 1)]
        [DataRow(1, 1073741825)]
        public async Task WrappedStrideAndPixelBufferLengthsAreRejectedBeforeAllocation(int width, int height)
        {
            // Both products would wrap to four bytes in unchecked 32-bit arithmetic.
            var payload = WorkerProtocol.CreateMessage(writer =>
            {
                writer.Write((byte)WorkerResponse.Success);
                writer.Write(width);
                writer.Write(height);
                writer.Write((int)SKColorType.Bgra8888);
                writer.Write((int)SKAlphaType.Premul);
                writer.Write(4);
                writer.Write(4);
                writer.Write(0);
            });
            using var worker = WithResponse(payload);
            var error = await Assert.ThrowsExactlyAsync<ParallelConversionException>(() =>
                worker.RenderPageAsync(0, default, ProcessorTransferMode.Ipc, Path.GetTempPath(), TestContext!.CancellationToken));

            Assert.AreEqual(ParallelConversionError.CommunicationFailed, error.Error);
            Assert.IsInstanceOfType<InvalidDataException>(error.InnerException);
            Assert.IsFalse(worker.IsReusable);
        }

        [TestMethod]
        public void EncodedIpcLimitIncludesHeaderAndDoesNotApplyToFiles()
        {
            const int headerSize = sizeof(byte) + 2 * sizeof(long);
            const long maximum = WorkerProtocol.MaximumMessageLength - headerSize;
            var header = WorkerProtocol.CreateEncodedImageHeader(123, maximum, ipc: true);
            using var reader = WorkerProtocol.CreateReader(header);

            Assert.HasCount(headerSize, header);
            WorkerProtocol.ThrowIfError(reader);
            Assert.AreEqual(123L, reader.ReadInt64());
            Assert.AreEqual(maximum, reader.ReadInt64());

            foreach (var length in new[] { maximum + 1, long.MaxValue })
            {
                var error = Assert.ThrowsExactly<ParallelConversionException>(() => WorkerProtocol.CreateEncodedImageHeader(1, length, ipc: true));

                Assert.AreEqual(ParallelConversionError.ResourceLimitExceeded, error.Error);
                Assert.HasCount(headerSize, WorkerProtocol.CreateEncodedImageHeader(1, length, ipc: false));
            }

            foreach (var length in new[] { 0, -1 })
            {
                var error = Assert.ThrowsExactly<ParallelConversionException>(() => WorkerProtocol.CreateEncodedImageHeader(1, length, ipc: false));

                Assert.AreEqual(ParallelConversionError.EncodingFailed, error.Error);
            }
        }

        [TestMethod]
        [DataRow(ProcessorTransferMode.Ipc)]
        [DataRow(ProcessorTransferMode.MemoryMappedFile)]
        public async Task MissingEncodedBytesInvalidateTheConnectionAndCleanUp(ProcessorTransferMode mode)
        {
            var directory = Directory.CreateTempSubdirectory("PDFtoImage.Tests.");

            try
            {
                using var worker = WithResponse(WorkerProtocol.CreateEncodedImageHeader(1, 123, ipc: false));
                var error = await Assert.ThrowsExactlyAsync<ParallelConversionException>(() =>
                    worker.EncodePageAsync(0, default, ImageEncodingFormat.Png, 100, mode, directory.FullName, TestContext!.CancellationToken));

                Assert.AreEqual(ParallelConversionError.CommunicationFailed, error.Error);
                Assert.IsFalse(worker.IsReusable);
                Assert.IsEmpty(directory.GetFileSystemInfos());
            }
            finally
            {
                directory.Delete();
            }
        }

        [TestMethod]
        [DataRow(true, 1L, 3L)]
        [DataRow(true, 0L, 4L)]
        [DataRow(false, 1L, 4L)]
        public async Task InvalidEncodedMetadataIsRejectedBeforeReadingImageBytes(bool ipc, long pixels, long length)
        {
            using var frame = new MemoryStream(WorkerProtocol.CreateMessage(writer =>
            {
                writer.Write(1 + 2 * sizeof(long) + 4);
                writer.Write((byte)WorkerResponse.Success);
                writer.Write(pixels);
                writer.Write(length);
            }));

            await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                WorkerProtocol.ReadEncodedImageAsync(frame, ipc, TestContext!.CancellationToken));
            Assert.AreEqual(frame.Length, frame.Position);
        }

        [TestMethod]
        public async Task EncodedResponseRejectsOversizedErrorFramesBeforeReadingTheBody()
        {
            using var frame = new MemoryStream(WorkerProtocol.CreateMessage(writer =>
            {
                writer.Write(WorkerProtocol.MaximumControlMessageLength + 1);
                writer.Write((byte)WorkerResponse.Error);
            }));

            await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                WorkerProtocol.ReadEncodedImageAsync(frame, true, TestContext!.CancellationToken));
        }

        [TestMethod]
        public void RenderOptionsRoundTripPreservesAllFields()
        {
            var expected = new RenderOptions(
                Dpi: 144,
                Width: 320,
                Height: null,
                WithAnnotations: true,
                WithFormFill: true,
                WithAspectRatio: true,
                Rotation: PdfRotation.Rotate270,
                AntiAliasing: PdfAntiAliasing.Text | PdfAntiAliasing.Paths,
                BackgroundColor: new SKColor(1, 2, 3, 4),
                Bounds: new RectangleF(1.25f, 2.5f, 300.75f, 400.5f),
                UseTiling: true,
                DpiRelativeToBounds: true,
                Grayscale: true);

            foreach (var options in new[] { expected, default, new RenderOptions(),
                new RenderOptions(Height: 123, BackgroundColor: new SKColor(0)) })
            {
                var message = WorkerProtocol.CreateMessage(writer => WorkerProtocol.WriteRenderOptions(writer, options));
                using var reader = WorkerProtocol.CreateReader(message);

                Assert.AreEqual(options, WorkerProtocol.ReadRenderOptions(reader));
                Assert.AreEqual(reader.BaseStream.Length, reader.BaseStream.Position);
            }
        }

        [TestMethod]
        public void WorkerPixelBufferIsBoundedAndFreedOnErrorOrUnload()
        {
            using var document = new WorkerDocument(new MemoryStream(Pdf, writable: false), null);
            var first = document.RentPixels(4096);
            document.ReleasePixels(first, completed: true);
            var smaller = document.RentPixels(2048);
            Assert.AreEqual(first, smaller);
            Assert.AreEqual(4096, document.RetainedPixelBytes);
            document.ReleasePixels(smaller, completed: true);

            var large = document.RentPixels(WorkerDocument.MaximumRetainedPixelBytes + 1);
            Assert.AreEqual(0, document.RetainedPixelBytes);
            document.ReleasePixels(large, completed: true);

            WorkerBitmapRenderer.Render(Stream.Null, document, 0, new RenderOptions(Width: 100, Height: 100), null, static () => { });
            Assert.AreEqual(100 * 100 * 4, document.RetainedPixelBytes);
            Assert.ThrowsExactly<IOException>(() =>
                WorkerBitmapRenderer.Render(Stream.Null, document, 0, new RenderOptions(Width: 80, Height: 80), null,
                    static () => throw new IOException("Response interrupted.")));
            Assert.AreEqual(0, document.RetainedPixelBytes);

            WorkerBitmapRenderer.Encode(Stream.Null, document, 0, new RenderOptions(Width: 100, Height: 100), null,
                ImageEncodingFormat.Png, 100, static () => { });
            Assert.AreEqual(100 * 100 * 4, document.RetainedPixelBytes);
            document.Dispose();
            Assert.AreEqual(0, document.RetainedPixelBytes);
        }

        [TestMethod]
        public async Task ReusedWorkerPixelsAreFullyInitializedWhenRenderOptionsChange()
        {
            using var document = new WorkerDocument(new MemoryStream(Pdf, writable: false), null);
            var options = new RenderOptions(Width: 4103, Height: 33, UseTiling: true, BackgroundColor: new SKColor(0x7F204080));
            WorkerBitmapRenderer.Render(Stream.Null, document, 0, new RenderOptions(Width: 4200, Height: 100), null, static () => { });
            var retained = document.RetainedPixelBytes;
            using var pipe = new MemoryStream();
            WorkerBitmapRenderer.Render(pipe, document, 0, options, null, static () => { });
            Assert.AreEqual(retained, document.RetainedPixelBytes);
            pipe.Position = 0;
            using var image = await WorkerProtocol.ReadIpcBitmapAsync(pipe, default, TestContext!.CancellationToken);
            using var expected = global::PDFtoImage.Conversion.ToImage(Pdf, options: options);
            AssertBitmapsEqual(expected, image);
        }

        [TestMethod]
        public async Task PooledEncodedResponseWritesOnlyItsPayload()
        {
            var payload = new byte[128 * 1024 + 17];
            new Random(17).NextBytes(payload);
            using var worker = WithResponse([.. WorkerProtocol.CreateEncodedImageHeader(1, payload.Length, ipc: true), .. payload]);
            using var image = await worker.EncodePageAsync(0, default, ImageEncodingFormat.Png, 100, ProcessorTransferMode.Ipc,
                Path.GetTempPath(), TestContext!.CancellationToken);
            using var destination = new MemoryStream();
            await image.CopyToAsync(destination, TestContext.CancellationToken);
            Assert.AreSequenceEqual(payload, destination.ToArray());
            image.Dispose();
            await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => image.CopyToAsync(destination, TestContext.CancellationToken));
            Assert.IsTrue(worker.IsReusable);
        }

        [TestMethod]
        public async Task TruncatedPooledEncodedResponseIsRejected()
        {
            using var stream = new MemoryStream();
            var length = 128 * 1024 + 17;
            var header = WorkerProtocol.CreateEncodedImageHeader(1, length, ipc: true);
            stream.Write(BitConverter.GetBytes(header.Length + length));
            stream.Write(header);
            stream.WriteByte(0xAB);
            stream.Position = 0;
            await Assert.ThrowsExactlyAsync<EndOfStreamException>(() =>
                WorkerProtocol.ReadEncodedImageAsync(stream, true, TestContext!.CancellationToken));
        }

        [TestMethod]
        public async Task RawBitmapLimitIsCheckedBeforeReadingAnyPixelBytes()
        {
            using var frame = new MemoryStream(WorkerProtocol.CreateMessage(writer =>
            {
                writer.Write(1 + 6 * sizeof(int) + 16);
                writer.Write((byte)WorkerResponse.Success);
                writer.Write(2);
                writer.Write(2);
                writer.Write((int)SKColorType.Bgra8888);
                writer.Write((int)SKAlphaType.Premul);
                writer.Write(8);
                writer.Write(16);
            }));

            var failure = await Assert.ThrowsExactlyAsync<ParallelConversionException>(() =>
                WorkerProtocol.ReadIpcBitmapAsync(frame, new ConversionLimits(null, null, 3, 16), TestContext!.CancellationToken));
            Assert.AreEqual(ParallelConversionError.ResourceLimitExceeded, failure.Error);
            Assert.AreEqual(frame.Length, frame.Position);
        }

        private sealed class InterruptedResponse : MemoryStream
        {
            private int _frames;
            private int _writes;
            internal long FailurePosition { get; private set; }

            public override void Flush() => _frames++;

            public override void Write(ReadOnlySpan<byte> buffer)
            {
                // Allow Hello, document load and the length prefix of the image response.
                if (_frames == 2 && ++_writes == 2)
                {
                    base.Write(buffer[..1]);
                    FailurePosition = Position;
                    throw new IOException("Image transfer interrupted.");
                }

                base.Write(buffer);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void PartialImageResponseTerminatesWorkerWithoutAppendingAnErrorFrame(bool encode)
        {
            using var requests = new MemoryStream();
            using var responses = new InterruptedResponse();

            WorkerProtocol.WriteMessage(requests, WorkerProtocol.CreateLoadDocumentHeader(null, Pdf.Length, Guid.NewGuid()), Pdf);
            WorkerProtocol.WriteMessage(requests, WorkerProtocol.CreateMessage(writer =>
            {
                writer.Write((byte)(encode ? WorkerCommand.EncodePage : WorkerCommand.RenderPage));
                writer.Write(0);
                WorkerProtocol.WriteNullableString(writer, null);
                if (encode)
                {
                    writer.Write((int)ImageEncodingFormat.Png);
                    writer.Write(100);
                }
                WorkerProtocol.WriteRenderOptions(writer, new RenderOptions(Dpi: 40));
            }));

            using var stream = new ReplayStream(requests.ToArray(), responses);

            Assert.AreEqual(1, WorkerHost.Run(stream));
            Assert.IsGreaterThan(0L, responses.FailurePosition);
            Assert.AreEqual(responses.FailurePosition, responses.Length);
        }

        [TestMethod]
        public async Task EncodedFileWriteFailureLeavesNextResponseReadable()
        {
            var directory = Directory.CreateTempSubdirectory("PDFtoImage.Tests.");
            try
            {
                using var requests = new MemoryStream();
                WorkerProtocol.WriteMessage(requests, WorkerProtocol.CreateLoadDocumentHeader(null, Pdf.Length, Guid.NewGuid()), Pdf);
                foreach (var target in new string?[] { directory.FullName, null })
                {
                    WorkerProtocol.WriteMessage(requests, WorkerProtocol.CreateMessage(writer =>
                    {
                        writer.Write((byte)WorkerCommand.EncodePage);
                        writer.Write(0);
                        WorkerProtocol.WriteNullableString(writer, target);
                        writer.Write((int)ImageEncodingFormat.Png);
                        writer.Write(100);
                        WorkerProtocol.WriteRenderOptions(writer, new RenderOptions(Dpi: 40));
                    }));
                }

                using var responses = new MemoryStream();
                using var replay = new ReplayStream(requests.ToArray(), responses);
                Assert.AreEqual(0, WorkerHost.Run(replay));
                responses.Position = 0;
                var cancellationToken = TestContext!.CancellationToken;
                await WorkerConnection.ReadHelloAsync(responses, cancellationToken);
                using (var loaded = WorkerProtocol.CreateReader((await WorkerProtocol.ReadMessageAsync(responses, cancellationToken))!))
                    WorkerProtocol.ThrowIfError(loaded);
                using (var failed = WorkerProtocol.CreateReader((await WorkerProtocol.ReadMessageAsync(responses, cancellationToken))!))
                    Assert.AreEqual(ParallelConversionError.TemporaryStorageFailed,
                        Assert.ThrowsExactly<ParallelConversionException>(() => WorkerProtocol.ThrowIfError(failed)).Error);
                using var success = WorkerProtocol.CreateReader((await WorkerProtocol.ReadMessageAsync(responses, cancellationToken))!);
                WorkerProtocol.ThrowIfError(success);
                Assert.IsGreaterThan(0L, success.ReadInt64());
                var length = success.ReadInt64();
                Assert.AreEqual(length, success.BaseStream.Length - success.BaseStream.Position);
                using var image = SKBitmap.Decode(success.ReadBytes((int)length));
                Assert.IsNotNull(image);
                Assert.AreEqual(responses.Length, responses.Position);
            }
            finally
            {
                directory.Delete();
            }
        }

        [TestMethod]
        public async Task RenderRequestRejectsTrailingBytesAndKeepsNextFrameSynchronized()
        {
            using var requests = new MemoryStream();
            var load = WorkerProtocol.CreateLoadDocumentHeader(null, Pdf.Length, Guid.NewGuid());
            await WorkerProtocol.WriteMessageAsync(requests, load, Pdf, TestContext!.CancellationToken);
            foreach (var trailingData in new[] { true, false })
            {
                var render = WorkerProtocol.CreateMessage(writer =>
                {
                    writer.Write((byte)WorkerCommand.RenderPage);
                    writer.Write(0);
                    WorkerProtocol.WriteNullableString(writer, null);
                    WorkerProtocol.WriteRenderOptions(writer, new RenderOptions(Dpi: 40));
                    if (trailingData)
                        writer.Write((byte)42);
                });
                await WorkerProtocol.WriteMessageAsync(requests, render, TestContext.CancellationToken);
            }

            using var responses = new MemoryStream();
            using var stream = new ReplayStream(requests.ToArray(), responses);
            Assert.AreEqual(0, WorkerHost.Run(stream));
            responses.Position = 0;
            await WorkerConnection.ReadHelloAsync(responses, TestContext.CancellationToken);
            var loaded = await WorkerProtocol.ReadMessageAsync(responses, TestContext.CancellationToken);
            using (var reader = WorkerProtocol.CreateReader(loaded!))
                WorkerProtocol.ThrowIfError(reader);
            var rejected = await WorkerProtocol.ReadMessageAsync(responses, TestContext.CancellationToken);
            using (var reader = WorkerProtocol.CreateReader(rejected!))
            {
                var error = Assert.ThrowsExactly<ParallelConversionException>(() => WorkerProtocol.ThrowIfError(reader));
                Assert.AreEqual(typeof(InvalidDataException).FullName, error.RemoteExceptionType);
            }
            using var bitmap = await WorkerProtocol.ReadIpcBitmapAsync(responses, default, TestContext.CancellationToken);
            using var expected = Conversion.ToImage(Pdf, options: new RenderOptions(Dpi: 40));
            AssertBitmapsEqual(expected, bitmap);
            Assert.AreEqual(responses.Length, responses.Position);
        }
    }
}
#endif
