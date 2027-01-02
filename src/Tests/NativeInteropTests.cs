using Microsoft.VisualStudio.TestTools.UnitTesting;
using PDFtoImage.Exceptions;
using PDFtoImage.FrameworkTests.NetStandard20Consumer;
using PDFtoImage.Internals;
using System;
using System.IO;
using System.Reflection;
using System.Runtime.Versioning;
using System.Threading.Tasks;
#if !NETFRAMEWORK
using System.Runtime.Loader;
#endif

namespace PDFtoImage.Tests
{
    [TestClass, DoNotParallelize]
    public sealed class NativeInteropTests : TestBase
    {
        private static byte[] ReadPdf() => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "..", "Assets", "SocialPreview.pdf"));

        [TestMethod]
        public void NetStandard20ConsumerCanUseIndexAndRange()
        {
            var libraryFramework = typeof(Conversion).Assembly.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName;
#if NETFRAMEWORK
            Assert.AreEqual(".NETStandard,Version=v2.0", libraryFramework);
#else
            Assert.AreEqual(typeof(NativeInteropTests).Assembly.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName, libraryFramework);
#endif
            var pdf = ReadPdf();
            var size = PageSelection.GetLastPageSize(pdf);
            Assert.IsGreaterThan(0, size.Width);
            Assert.AreEqual((int)size.Width, PageSelection.RenderLastPageWidth(pdf));
            Assert.AreEqual((int)size.Width, PageSelection.RenderFirstPageWidth(pdf));
        }

        [TestMethod]
        public async Task NetStandard20ConsumerCanUseAsyncInterfaces()
        {
            var pdf = ReadPdf();
            using var image = Conversion.ToImage(pdf, options: new RenderOptions(Dpi: 72));
            Assert.AreEqual(image.Width * 2, await PageSelection.RenderAsync(pdf, TestContext!.CancellationToken));
        }

        [TestMethod]
        public void LegacyPolyfillReferencesResolveToCurrentTypes()
        {
            // Libraries built against PDFtoImage 6.0 on .NET Framework reference these types in PDFtoImage.
            var assembly = typeof(Conversion).Assembly;
            Assert.AreEqual(typeof(Index), assembly.GetType("System.Index", throwOnError: true));
            Assert.AreEqual(typeof(Range), assembly.GetType("System.Range", throwOnError: true));

            foreach (var name in new[]
            {
                "System.Diagnostics.CodeAnalysis.DoesNotReturnAttribute",
                "System.Diagnostics.CodeAnalysis.NotNullWhenAttribute",
                "System.Runtime.CompilerServices.IsExternalInit"
            })
            {
                var type = assembly.GetType(name, throwOnError: true)!;
#if NETFRAMEWORK
                Assert.IsFalse(type.IsPublic, name);
#else
                Assert.AreEqual(typeof(object).Assembly.GetType(name, throwOnError: true), type);
#endif
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void FailedNativeCallDoesNotReuseDocumentError(bool createBitmap)
        {
            using var file = new PdfFile(new MemoryStream(ReadPdf()), null, disposeStream: true);
            var document = (IntPtr)typeof(PdfFile).GetField("_document", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(file)!;
            using var encrypted = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "..", "Assets", "SocialPreview with password 123456 (AES-256).pdf"));
            Assert.ThrowsExactly<PdfPasswordProtectedException>(() => Conversion.GetPageCount(encrypted, leaveOpen: true));

            var handle = createBitmap
                ? NativeMethods.Bitmap_CreateEx(0, 1, NativeMethods.FPDFBitmap.BGRA, IntPtr.Zero, 0, out NativeMethods.FPDF_ERR error)
                : NativeMethods.LoadPage(document, int.MaxValue, out error);

            Assert.AreEqual(IntPtr.Zero, handle);
            Assert.AreEqual(NativeMethods.FPDF_ERR.UNKNOWN, error);
            Assert.IsInstanceOfType<PdfUnknownException>(PdfException.CreateException(error));
        }

        [TestMethod]
        public void FailedPageLoadThrowsGenericPdfException()
        {
            using var file = new PdfFile(new MemoryStream(ReadPdf()), null, disposeStream: true);
            Assert.ThrowsExactly<PdfUnknownException>(() =>
                file.OpenPage(int.MaxValue, renderFormFill: false).Dispose());
        }

        [TestMethod]
        public void ExplicitLibraryDisposalAllowsReload()
        {
            var singleton = typeof(PdfLibrary).GetField("_library", BindingFlags.Static | BindingFlags.NonPublic)!;
            Assert.AreEqual(1, Conversion.GetPageCount(new MemoryStream(ReadPdf())));
            var first = (PdfLibrary)singleton.GetValue(null)!;

            first.Dispose();
            first.Dispose();
            Assert.AreEqual(1, Conversion.GetPageCount(new MemoryStream(ReadPdf())));
            Assert.AreNotSame(first, singleton.GetValue(null));

            first.Dispose();
            Assert.AreEqual(1, Conversion.GetPageCount(new MemoryStream(ReadPdf())));
        }

#if !NETFRAMEWORK
        [TestMethod]
        public async Task SeparateLoadContextsSharePdfiumMonitorAndCanUnload()
        {
            const string childVariable = "PDFTOIMAGE_TEST_ASSEMBLY_LOAD_CONTEXT";
            if (Environment.GetEnvironmentVariable(childVariable) == "1")
            {
                var pdf = ReadPdf();
                using var document = PdfDocument.Open(pdf);
                var context = new AssemblyLoadContext("PDFium alternate load context", isCollectible: true);
                try
                {
                    var assembly = context.LoadFromAssemblyPath(typeof(Conversion).Assembly.Location);
                    Assert.AreNotSame(typeof(Conversion).Assembly, assembly);
                    const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
                    var firstLock = typeof(NativeMethods).GetField("LockString", flags)!.GetValue(null)!;
                    var secondLock = assembly.GetType(typeof(NativeMethods).FullName!, throwOnError: true)!
                        .GetField("LockString", flags)!.GetValue(null)!;
                    Assert.AreSame(firstLock, secondLock);

                    var secondCall = assembly.GetType(typeof(Conversion).FullName!, throwOnError: true)!
                        .GetMethod(nameof(Conversion.GetPageCount), [typeof(byte[]), typeof(string)])!;
                    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var cancellationToken = TestContext!.CancellationToken;
                    Task<object?> blocked;
                    lock (firstLock)
                    {
                        blocked = Task.Run(() =>
                        {
                            started.SetResult();
                            return secondCall.Invoke(null, [pdf, null]);
                        }, cancellationToken);
                        Assert.IsTrue(started.Task.Wait(TimeSpan.FromSeconds(5), cancellationToken));
                        Assert.IsFalse(blocked.Wait(TimeSpan.FromMilliseconds(100), cancellationToken));
                    }

                    Assert.AreEqual(1, await blocked.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken));
                }
                finally
                {
                    context.Unload();
                }

                using var rendered = document.ToImage(options: new RenderOptions(Dpi: 36));
                Assert.IsGreaterThan(0, rendered.Width);
                return;
            }

            await TestUtils.RunInChildAsync($"{typeof(NativeInteropTests).FullName}.{nameof(SeparateLoadContextsSharePdfiumMonitorAndCanUnload)}", childVariable);
        }
#endif

#if NETFRAMEWORK
        [TestMethod]
        public async Task AppDomainUnloadDoesNotDestroySharedLibrary()
        {
            const string childVariable = "PDFTOIMAGE_TEST_APPDOMAIN_UNLOAD";
            if (Environment.GetEnvironmentVariable(childVariable) == "1")
            {
                var pdf = ReadPdf();
                Assert.AreEqual(1, Conversion.GetPageCount(new MemoryStream(pdf)));
                var domain = AppDomain.CreateDomain("PDFium unload regression", null,
                    new AppDomainSetup { ApplicationBase = AppContext.BaseDirectory });
                try
                {
                    var reader = (DomainPdfReader)domain.CreateInstanceAndUnwrap(
                        typeof(DomainPdfReader).Assembly.FullName, typeof(DomainPdfReader).FullName);
                    Assert.AreEqual(1, reader.GetPageCount(pdf));
                }
                finally
                {
                    AppDomain.Unload(domain);
                }
                Assert.AreEqual(1, Conversion.GetPageCount(new MemoryStream(pdf)));
                return;
            }

            // A regression can crash in native code. Keep it out of the parent test process.
            await TestUtils.RunInChildAsync($"{typeof(NativeInteropTests).FullName}.{nameof(AppDomainUnloadDoesNotDestroySharedLibrary)}", childVariable);
        }

        public sealed class DomainPdfReader : MarshalByRefObject
        {
            public int GetPageCount(byte[] pdf) => Conversion.GetPageCount(new MemoryStream(pdf));
        }
#endif
    }
}
