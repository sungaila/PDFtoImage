using PDFtoImage.Exceptions;
using System;
using System.IO;
using System.Runtime.Versioning;

namespace PDFtoImage.Parallel.Internals
{
    [SupportedOSPlatform("windows10.0")]
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("macos")]
    internal static class WorkerHost
    {
        internal static int Run(Stream stream)
        {
            try
            {
                WorkerProtocol.WriteMessage(stream, WorkerProtocol.CreateMessage(writer =>
                {
                    writer.Write((byte)WorkerResponse.Hello);
                    writer.Write(WorkerProtocol.Version);
                }));

                WorkerDocument? document = null;
                Guid? documentId = null;

                try
                {
                    while (WorkerProtocol.ReadMessage(stream) is { } message)
                    {
                        using var reader = WorkerProtocol.CreateReader(message);
                        var command = (WorkerCommand)reader.ReadByte();
                        var responseStarted = false;
                        var hasPassword = false;

                        try
                        {
                            byte[] response;

                            switch (command)
                            {
                                case WorkerCommand.LoadDocument:
                                case WorkerCommand.LoadDocumentFile:
                                    var fromFile = command == WorkerCommand.LoadDocumentFile;
                                    var password = WorkerProtocol.ReadNullableString(reader);

                                    hasPassword = !string.IsNullOrEmpty(password);

                                    var length = fromFile ? 0 : reader.ReadInt32();
                                    var loadedDocumentId = ReadDocumentId(reader);
                                    var limits = ConversionLimits.Read(reader);

                                    document?.Dispose();
                                    document = null;
                                    documentId = null;

                                    Stream pdf;

                                    if (fromFile)
                                    {
                                        var path = reader.ReadString();

                                        CheckEnd(reader);
                                        pdf = OpenPdf(path, limits);
                                    }
                                    else
                                    {
                                        if (length < 0 || length != message.Length - reader.BaseStream.Position)
                                            throw new InvalidDataException("The PDF request has an invalid payload length.");

                                        limits.CheckPdfLength(length);
                                        pdf = new MemoryStream(message, (int)reader.BaseStream.Position, length, false);
                                    }

                                    try
                                    {
                                        document = new WorkerDocument(pdf, password, limits);
                                    }
                                    catch
                                    {
                                        pdf.Dispose();
                                        throw;
                                    }

                                    documentId = loadedDocumentId;
                                    response = Success(writer => writer.Write(document.PageCount));
                                    break;

                                case WorkerCommand.GetPageSize:
                                    var sizePage = reader.ReadInt32();

                                    CheckEnd(reader);

                                    var size = RequireDocument(document).PageSizes[sizePage];

                                    response = Success(writer =>
                                    {
                                        writer.Write(size.Width);
                                        writer.Write(size.Height);
                                    });
                                    break;

                                case WorkerCommand.GetPageSizes:
                                    CheckEnd(reader);

                                    var sizes = RequireDocument(document).PageSizes;
                                    var maximumCount = (WorkerProtocol.MaximumMessageLength - 1 - sizeof(int)) / (2 * sizeof(float));

                                    if (sizes.Count > maximumCount)
                                        throw ConversionLimits.Exceeded("page sizes in one response", maximumCount);

                                    response = Success(writer =>
                                    {
                                        writer.Write(sizes.Count);

                                        foreach (var pageSize in sizes)
                                        {
                                            writer.Write(pageSize.Width);
                                            writer.Write(pageSize.Height);
                                        }
                                    });
                                    break;

                                case WorkerCommand.RenderPage:
                                case WorkerCommand.EncodePage:
                                    var page = reader.ReadInt32();
                                    var outputPath = WorkerProtocol.ReadNullableString(reader);
                                    var encode = command == WorkerCommand.EncodePage;
                                    var format = encode ? (ImageEncodingFormat)reader.ReadInt32() : default;
                                    var quality = encode ? reader.ReadInt32() : 0;
                                    var options = WorkerProtocol.ReadRenderOptions(reader);

                                    CheckEnd(reader);

                                    var current = RequireDocument(document);

                                    if (encode)
                                        WorkerBitmapRenderer.Encode(stream, current, page, options, outputPath, format, quality, () => responseStarted = true);
                                    else
                                        WorkerBitmapRenderer.Render(stream, current, page, options, outputPath, () => responseStarted = true);
                                    continue;

                                case WorkerCommand.UnloadDocument:
                                    var unloadDocumentId = ReadDocumentId(reader);

                                    CheckEnd(reader);
                                    if (documentId == unloadDocumentId)
                                    {
                                        document?.Dispose();
                                        document = null;
                                        documentId = null;
                                    }

                                    response = [(byte)WorkerResponse.Success];
                                    break;

                                default:
                                    throw new InvalidDataException("The worker received an unknown command.");
                            }

                            responseStarted = true;
                            WorkerProtocol.WriteMessage(stream, response);
                        }
                        catch (Exception exception) when (!responseStarted)
                        {
                            if (command is WorkerCommand.RenderPage or WorkerCommand.EncodePage)
                                document?.DiscardPixelBuffer();
                            WorkerProtocol.WriteMessage(stream, WorkerProtocol.CreateErrorResponse(exception, Classify(command, exception, hasPassword)));
                        }
                    }

                    return 0;
                }
                finally
                {
                    document?.Dispose();
                }
            }
            catch
            {
                // A failed write can leave a partial frame. Closing the pipe is the only safe response.
                return 1;
            }
        }

        private static FileStream OpenPdf(string path, ConversionLimits limits)
        {
            FileStream? file = null;

            try
            {
                file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, FileOptions.RandomAccess);
                limits.CheckPdfLength(file.Length);

                return file;
            }
            catch (Exception exception)
            {
                file?.Dispose();
                if (exception is IOException or UnauthorizedAccessException)
                    throw ParallelConversionException.FromError(ParallelConversionError.DocumentAccessFailed, "The worker could not read the PDF file.", exception);
                throw;
            }
        }

        private static WorkerDocument RequireDocument(WorkerDocument? document) =>
            document ?? throw new InvalidDataException("No PDF document has been loaded.");

        private static Guid ReadDocumentId(BinaryReader reader)
        {
            var bytes = reader.ReadBytes(16);

            return bytes.Length == 16 ? new Guid(bytes) : throw new InvalidDataException("The worker received an incomplete document identifier.");
        }

        private static void CheckEnd(BinaryReader reader)
        {
            if (reader.BaseStream.Position != reader.BaseStream.Length)
                throw new InvalidDataException("The worker request contains unexpected trailing data.");
        }

        private static byte[] Success(Action<BinaryWriter> write) => WorkerProtocol.CreateMessage(writer =>
        {
            writer.Write((byte)WorkerResponse.Success);
            write(writer);
        });

        private static ParallelConversionError Classify(WorkerCommand command, Exception exception, bool hasPassword) => exception switch
        {
            PdfInvalidFormatException => ParallelConversionError.InvalidDocument,
            PdfPasswordProtectedException => hasPassword ? ParallelConversionError.InvalidPassword : ParallelConversionError.PasswordRequired,
            PdfUnsupportedSecuritySchemeException => ParallelConversionError.UnsupportedDocumentSecurity,
            PdfCannotOpenFileException => ParallelConversionError.DocumentAccessFailed,
            PdfPageNotFoundException => ParallelConversionError.PageNotFound,
            PdfUnknownException when command is WorkerCommand.LoadDocument or WorkerCommand.LoadDocumentFile => ParallelConversionError.InvalidDocument,
            ArgumentOutOfRangeException { ParamName: "page" or "index" } => ParallelConversionError.PageNotFound,
            ArgumentException when command is WorkerCommand.RenderPage or WorkerCommand.EncodePage => ParallelConversionError.InvalidRenderOptions,
            InvalidDataException or EndOfStreamException => ParallelConversionError.CommunicationFailed,
            IOException when command is WorkerCommand.LoadDocument or WorkerCommand.LoadDocumentFile => ParallelConversionError.DocumentAccessFailed,
            _ when command is WorkerCommand.RenderPage or WorkerCommand.EncodePage => ParallelConversionError.RenderFailed,
            _ => ParallelConversionError.Unknown
        };
    }
}
