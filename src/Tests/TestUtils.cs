using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkiaSharp;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace PDFtoImage.Tests
{
    public static class TestUtils
    {
        internal static async Task RunInChildAsync(string testName, string childVariable)
        {
            var assembly = typeof(TestUtils).Assembly.Location;
#if NETFRAMEWORK
            var executable = assembly;
            var prefix = "";
#else
            var executable = Environment.ProcessPath!;
            var prefix = Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
                ? $"\"{assembly}\" " : "";
#endif
            var start = new ProcessStartInfo(executable)
            {
                Arguments = $"{prefix}--filter FullyQualifiedName={testName} --output Minimal --progress off",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            start.EnvironmentVariables[childVariable] = "1";
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(20000))
            {
                process.Kill();
                Assert.Fail($"Child test timed out: {testName}.");
            }

            Assert.AreEqual(0, process.ExitCode, await output.ConfigureAwait(false) + await error.ConfigureAwait(false));
        }

        public static void CompareStreams(string expectedFilePath, Stream outputStream)
        {
            using var expectedStream = GetExpectedStream(expectedFilePath);
            CompareStreams(expectedStream, outputStream);
        }

        public static void CompareStreams(Stream expectedStream, Stream outputStream)
        {
#if CANARY
            try
            {
                CompareBytes(expectedStream, outputStream);
            }
            catch (AssertFailedException)
            {
                TestBase.CheckPixels(expectedStream, outputStream);
            }
#else
            CompareBytes(expectedStream, outputStream);
#endif
        }

        private static void CompareBytes(Stream expectedStream, Stream outputStream)
        {
            Assert.IsNotNull(outputStream);
            Assert.AreNotEqual(0, outputStream.Length);
            Assert.AreEqual(expectedStream.Length, outputStream.Length);

            expectedStream.Position = 0;
            outputStream.Position = 0;

            const int BufferSize = 64 * 1024;

            var expectedBuffer = System.Buffers.ArrayPool<byte>.Shared.Rent(BufferSize);
            var outputBuffer = System.Buffers.ArrayPool<byte>.Shared.Rent(BufferSize);

            try
            {
                long position = 0;

                while (position < expectedStream.Length)
                {
                    var count = (int)Math.Min(BufferSize, expectedStream.Length - position);

                    ReadExactly(expectedStream, expectedBuffer, count);
                    ReadExactly(outputStream, outputBuffer, count);

                    if (!expectedBuffer.AsSpan(0, count).SequenceEqual(outputBuffer.AsSpan(0, count)))
                    {
                        for (var i = 0; i < count; i++)
                        {
                            if (expectedBuffer[i] != outputBuffer[i])
                            {
                                Assert.Fail(
                                    $"Streams differ at byte position {position + i}. " +
                                    $"Expected: {expectedBuffer[i]}, Actual: {outputBuffer[i]}.");
                            }
                        }
                    }

                    position += count;
                }
            }
            finally
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(expectedBuffer);
                System.Buffers.ArrayPool<byte>.Shared.Return(outputBuffer);
            }
        }

        private static void ReadExactly(Stream stream, byte[] buffer, int count)
        {
#if NET7_0_OR_GREATER
            stream.ReadExactly(buffer, 0, count);
#else
            var offset = 0;

            while (offset < count)
            {
                var read = stream.Read(
                    buffer,
                    offset,
                    count - offset);

                if (read == 0)
                    throw new EndOfStreamException();

                offset += read;
            }
#endif
        }

        public static void AssertBitmapsEqual(SKBitmap expected, SKBitmap actual)
        {
            Assert.AreEqual(expected.Width, actual.Width);
            Assert.AreEqual(expected.Height, actual.Height);
            Assert.AreEqual(expected.ColorType, actual.ColorType);
            Assert.AreEqual(expected.AlphaType, actual.AlphaType);
            Assert.AreEqual(expected.RowBytes, actual.RowBytes);

            if (!expected.GetPixelSpan().SequenceEqual(actual.GetPixelSpan()))
            {
                Assert.Fail("The bitmap pixel data differs.");
            }
        }

        internal static void AssertBitmapMatchesPng(string expectedPath, SKBitmap actual)
        {
            if (TestBase.SaveOutputInGeneratedFolder)
            {
                using var output = CreateOutputStream(expectedPath);
                actual.Encode(output, SKEncodedImageFormat.Png, 100);
            }

            using var stream = GetExpectedStream(expectedPath);
            using var codec = SKCodec.Create(stream);
            using var expected = SKBitmap.Decode(codec, codec.Info.WithColorType(actual.ColorType).WithAlphaType(actual.AlphaType));
            AssertBitmapsEqual(expected, actual);
        }

        public static string GetPlatformAsString()
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return OSPlatform.Windows.ToString();
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                return OSPlatform.Linux.ToString();
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                return OSPlatform.OSX.ToString();
            }


            throw new PlatformNotSupportedException();
        }

        public static FileStream GetInputStream(string filePath)
        {
            return new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
        }

        public static FileStream GetExpectedStream(string filePath)
        {
            if (!File.Exists(filePath))
                Assert.Inconclusive($"The expected asset '{filePath}' could not be found.");

            return new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
        }

#if NET9_0_OR_GREATER
        private static readonly System.Threading.Lock _lockObject = new();
#else
        private static readonly object _lockObject = new();
#endif

        public static Stream CreateOutputStream(string expectedPath)
        {
            if (!TestBase.SaveOutputInGeneratedFolder)
                return new MemoryStream();

            var outputPath = expectedPath.Replace("Expected", "Generated");

            lock (_lockObject)
            {
                if (!File.Exists(outputPath))
                {
                    var directory = Path.GetDirectoryName(outputPath);
                    if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                        Directory.CreateDirectory(directory);

                    return new FileStream(
                        outputPath,
                        FileMode.CreateNew,
                        FileAccess.ReadWrite,
                        FileShare.None,
                        4096,
                        FileOptions.SequentialScan);
                }
            }

            return new MemoryStream();
        }
    }
}
