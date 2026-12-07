using System.Buffers.Binary;

namespace ImageOptimizer.Core;

internal static class MetadataRemoval
{
    internal static bool IsRemovablePngChunk(ReadOnlySpan<byte> chunk)
    {
        ReadOnlySpan<byte> type = chunk.Slice(4, 4);
        return (type[0] & 0x20) != 0 && !type.SequenceEqual("tRNS"u8);
    }

    internal static bool IsRemovableJpegSegment(byte marker, ReadOnlySpan<byte> payload)
    {
        return marker == 0xfe ||
            (marker is >= 0xe0 and <= 0xef &&
             !(marker == 0xe0 && payload.StartsWith("JFIF\0"u8)) &&
             !(marker == 0xee && payload.StartsWith("Adobe"u8)));
    }

    internal static byte[] Remove(byte[] original, ImageFormat format, out int removed)
    {
        removed = 0;
        if (format == ImageFormat.WebP)
        {
            return original;
        }

        using MemoryStream output = new();
        if (format == ImageFormat.Png)
        {
            output.Write(original.AsSpan(0, 8));
            int position = 8;
            while (position < original.Length)
            {
                int size = checked((int)BinaryPrimitives.ReadUInt32BigEndian(original.AsSpan(position, 4)) + 12);
                ReadOnlySpan<byte> chunk = original.AsSpan(position, size);
                if (IsRemovablePngChunk(chunk))
                {
                    removed++;
                }
                else
                {
                    output.Write(chunk);
                }

                position += size;
            }
        }
        else
        {
            int position = 2;
            int copyFrom = 0;
            bool scan = false;
            while (position < original.Length)
            {
                if (scan)
                {
                    while (position < original.Length && original[position] != 0xff)
                    {
                        position++;
                    }
                }

                int markerStart = position++;
                while (position < original.Length && original[position] == 0xff)
                {
                    position++;
                }

                byte marker = original[position++];
                if (scan && (marker == 0 || marker is >= 0xd0 and <= 0xd7))
                {
                    continue;
                }

                scan = false;
                if (marker == 0xd9)
                {
                    break;
                }

                int length = BinaryPrimitives.ReadUInt16BigEndian(original.AsSpan(position, 2));
                position += length;
                if (IsRemovableJpegSegment(marker, original.AsSpan(position - length + 2, length - 2)))
                {
                    output.Write(original.AsSpan(copyFrom, markerStart - copyFrom));
                    copyFrom = position;
                    removed++;
                }

                scan = marker == 0xda;
            }

            output.Write(original.AsSpan(copyFrom));
        }

        return output.ToArray();
    }

}
