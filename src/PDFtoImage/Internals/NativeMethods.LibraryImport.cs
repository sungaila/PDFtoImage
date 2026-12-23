#if NET6_0_OR_GREATER
using System;
using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
#if BROWSER
// PDFium uses 32-bit unsigned long on wasm32. The Mono interpreter requires
// the scalar type at the native boundary in builds without marshal-ilgen.
using PdfiumULong = System.UInt32;
#else
using PdfiumULong = System.Runtime.InteropServices.CULong;
#endif

namespace PDFtoImage.Internals
{
    internal static partial class NativeMethods
    {
        private static PdfiumULong ToPdfiumULong(nuint value) =>
#if BROWSER
            checked((uint)value);
#else
            new(value);
#endif

        private static ulong FromPdfiumULong(PdfiumULong value) =>
#if BROWSER
            value;
#else
            value.Value.ToUInt64();
#endif

        public static bool Bitmap_FillRect(IntPtr bitmapHandle, int left, int top, int width, int height, uint color)
        {
            lock (LockString)
            {
                return Imports.FPDFBitmap_FillRect(bitmapHandle, left, top, width, height, ToPdfiumULong(color)) != 0;
            }
        }

        public static bool GetPageSizeByIndex(IntPtr document, int page_index, out double width, out double height)
        {
            lock (LockString)
            {
                return Imports.FPDF_GetPageSizeByIndex(document, page_index, out width, out height) != 0;
            }
        }

        private static FPDF_ERR GetLastErrorCore()
            => (FPDF_ERR)checked((uint)FromPdfiumULong(Imports.FPDF_GetLastError()));

        private unsafe static IntPtr CreateAvailFileAccessState(long length, int id)
        {
            delegate* unmanaged[Cdecl]<IntPtr, PdfiumULong, IntPtr, PdfiumULong, int> getBlock = &FPDF_GetBlock;
            var access = new FPDF_FILEACCESS(ToPdfiumULong(checked((nuint)length)), getBlock, id);

            var fileAccessState = Marshal.AllocHGlobal(sizeof(FPDF_FILEACCESS));

            try
            {
                *(FPDF_FILEACCESS*)fileAccessState = access;
                return fileAccessState;
            }
            catch
            {
                Marshal.FreeHGlobal(fileAccessState);
                throw;
            }
        }

        private static IntPtr Avail_GetDocumentCore(IntPtr avail, string? password)
            => Imports.FPDFAvail_GetDocument(avail, password);

        private unsafe static IntPtr GetIsDataAvailCallbackPointer()
        {
            delegate* unmanaged[Cdecl]<IntPtr, nuint, nuint, int> callback = &FX_IsDataAvail;
            return (IntPtr)callback;
        }

        private unsafe static IntPtr GetAddSegmentCallbackPointer()
        {
            delegate* unmanaged[Cdecl]<IntPtr, nuint, nuint, void> callback = &FX_AddSegment;
            return (IntPtr)callback;
        }

        // PDFtoImage gives PDFium a complete seekable stream, matching pdfium_test's local-file
        // availability provider: all requested byte ranges are reported as present and download
        // hints are intentionally ignored.
        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static int FX_IsDataAvail(IntPtr param, nuint offset, nuint size) => 1;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static void FX_AddSegment(IntPtr param, nuint offset, nuint size) { }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static int FPDF_GetBlock(IntPtr param, PdfiumULong position, IntPtr buffer, PdfiumULong size)
        {
            byte[]? rentedBuffer = null;

            try
            {
                var streamId = checked((int)param.ToInt64());
                var nativePosition = FromPdfiumULong(position);
                var nativeSize = FromPdfiumULong(size);

                if (nativePosition > long.MaxValue)
                    return 0;

                if (nativeSize > int.MaxValue)
                    return 0;

                var positionConverted = (long)nativePosition;
                var sizeConverted = (int)nativeSize;

                if (sizeConverted == 0)
                    return 1;

                if (buffer == IntPtr.Zero)
                    return 0;

                var stream = StreamManager.Get(streamId);

                if (stream == null || !stream.CanRead || !stream.CanSeek)
                    return 0;

                stream.Position = positionConverted;

                // avoid retaining full PDF arrays in the pool for large native read requests
                rentedBuffer = ArrayPool<byte>.Shared.Rent(Math.Min(sizeConverted, RentedBufferSize));

                var totalRead = 0;

                while (totalRead < sizeConverted)
                {
                    var read = stream.Read(rentedBuffer, 0, Math.Min(rentedBuffer.Length, sizeConverted - totalRead));

                    if (read <= 0)
                        return 0;

                    Marshal.Copy(rentedBuffer, 0, IntPtr.Add(buffer, totalRead), read);
                    totalRead += read;
                }

                return 1;
            }
            catch
            {
                return 0;
            }
            finally
            {
                if (rentedBuffer != null)
                {
                    try
                    {
                        ArrayPool<byte>.Shared.Return(rentedBuffer, clearArray: false);
                    }
                    catch { }
                }
            }
        }

        private static partial class Imports
        {
            private const string LibraryName =
#if IOS
            // iOS apps must not contain standalone dylibs, so pdfium is embedded as pdfium.framework instead
            "@rpath/pdfium.framework/pdfium";
#else
            "pdfium";
#endif

            [LibraryImport(LibraryName)]
            [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
            public static partial void FPDF_InitLibrary();

            [LibraryImport(LibraryName)]
            [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
            public static partial void FPDF_DestroyLibrary();

            [LibraryImport(LibraryName)]
            [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
            public static partial void FPDF_CloseDocument(IntPtr document);

            [LibraryImport(LibraryName)]
            [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
            public static partial int FPDF_GetPageCount(IntPtr document);

            [LibraryImport(LibraryName)]
            [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
            public static partial IntPtr FPDF_LoadPage(IntPtr document, int page_index);

            [LibraryImport(LibraryName)]
            [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
            public static partial void FORM_OnAfterLoadPage(IntPtr page, IntPtr _form);

            [LibraryImport(LibraryName)]
            [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
            public static partial double FPDF_GetPageWidth(IntPtr page);

            [LibraryImport(LibraryName)]
            [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
            public static partial double FPDF_GetPageHeight(IntPtr page);

            [LibraryImport(LibraryName)]
            [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
            public static partial void FORM_OnBeforeClosePage(IntPtr page, IntPtr _form);

            [LibraryImport(LibraryName)]
            [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
            public static partial void FPDF_ClosePage(IntPtr page);

            [LibraryImport(LibraryName)]
            [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
            public static partial void FPDF_RenderPageBitmap(IntPtr bitmap, IntPtr page, int start_x, int start_y, int size_x, int size_y, int rotate, int flags);

            [LibraryImport(LibraryName)]
            [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
            public static partial int FPDF_GetPageSizeByIndex(IntPtr document, int page_index, out double width, out double height);

            [LibraryImport(LibraryName)]
            [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
            public static partial IntPtr FPDFBitmap_CreateEx(int width, int height, int format, IntPtr first_scan, int stride);

            [LibraryImport(LibraryName)]
            [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
            public static partial int FPDFBitmap_FillRect(IntPtr bitmapHandle, int left, int top, int width, int height, PdfiumULong color);

            [LibraryImport(LibraryName)]
            [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
            public static partial void FPDFBitmap_Destroy(IntPtr bitmapHandle);

            [LibraryImport(LibraryName)]
            [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
            public static partial PdfiumULong FPDF_GetLastError();

            [LibraryImport(LibraryName)]
            [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
            public static partial void FPDF_FFLDraw(IntPtr form, IntPtr bitmap, IntPtr page, int start_x, int start_y, int size_x, int size_y, int rotate, int flags);

            [LibraryImport(LibraryName)]
            [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
            public static partial void FPDF_RemoveFormFieldHighlight(IntPtr form);

            [LibraryImport(LibraryName)]
            [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
            public static partial IntPtr FPDFAvail_Create(IntPtr file_avail, IntPtr file);

            [LibraryImport(LibraryName)]
            [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
            public static partial void FPDFAvail_Destroy(IntPtr avail);

            [LibraryImport(LibraryName)]
            [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
            public static partial int FPDFAvail_IsDocAvail(IntPtr avail, IntPtr hints);

            [LibraryImport(LibraryName)]
            [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
            public static partial int FPDFAvail_IsPageAvail(IntPtr avail, int page_index, IntPtr hints);

            [LibraryImport(LibraryName)]
            [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
            public static partial int FPDFAvail_IsFormAvail(IntPtr avail, IntPtr hints);

            [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf8)]
            [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
            public static partial IntPtr FPDFAvail_GetDocument(IntPtr avail, string? password);

            [LibraryImport(LibraryName)]
            [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
            public static partial IntPtr FPDFDOC_InitFormFillEnvironment(IntPtr document, IntPtr formInfo);

            [LibraryImport(LibraryName)]
            [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
            public static partial void FPDFDOC_ExitFormFillEnvironment(IntPtr handle);
        }

        [StructLayout(LayoutKind.Sequential)]
        public unsafe readonly struct FPDF_FILEACCESS(PdfiumULong m_FileLen, delegate* unmanaged[Cdecl]<IntPtr, PdfiumULong, IntPtr, PdfiumULong, int> m_GetBlock, IntPtr m_Param)
        {
            private readonly PdfiumULong m_FileLen = m_FileLen;
            private readonly delegate* unmanaged[Cdecl]<IntPtr, PdfiumULong, IntPtr, PdfiumULong, int> m_GetBlock = m_GetBlock;
            private readonly IntPtr m_Param = m_Param;
        }

    }
}
#endif
