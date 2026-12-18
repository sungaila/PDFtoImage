using System.IO;

namespace PDFtoImage.Parallel.Internals
{
    internal readonly record struct ConversionLimits(long? MaxPdfBytes, int? MaxPageCount, long? MaxRenderPixels, long? MaxBitmapBytes)
    {
        internal void CheckPdfLength(long length) => Check(length, MaxPdfBytes, "PDF bytes");

        internal void CheckPageCount(int count) => Check(count, MaxPageCount, "PDF pages");

        internal void CheckBitmap(int width, int height, long stride)
        {
            Check((long)width * height, MaxRenderPixels, "rendered pixels");
            Check(checked(stride * height), MaxBitmapBytes, "raw bitmap bytes");
        }

        internal static ParallelConversionException Exceeded(string resource, long limit) =>
            ParallelConversionException.FromError(ParallelConversionError.ResourceLimitExceeded, $"The request exceeds the limit of {limit} {resource}.");

        private static void Check(long value, long? maximum, string resource)
        {
            if (maximum is long limit && value > limit)
                throw Exceeded(resource, limit);
        }

        internal void Write(BinaryWriter writer)
        {
            writer.Write(MaxPdfBytes ?? 0);
            writer.Write(MaxPageCount ?? 0);
            writer.Write(MaxRenderPixels ?? 0);
            writer.Write(MaxBitmapBytes ?? 0);
        }

        internal static ConversionLimits Read(BinaryReader reader)
        {
            var bytes = ReadLimit(reader.ReadInt64());
            var pages = ReadLimit(reader.ReadInt32());
            var pixels = ReadLimit(reader.ReadInt64());
            var bitmap = ReadLimit(reader.ReadInt64());

            return new ConversionLimits(bytes, (int?)pages, pixels, bitmap);
        }

        private static long? ReadLimit(long value) => value switch
        {
            > 0 => value,
            0 => null,
            _ => throw new InvalidDataException("A conversion limit is negative.")
        };
    }
}