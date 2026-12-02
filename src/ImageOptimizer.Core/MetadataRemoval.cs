using System.Buffers.Binary;

namespace ImageOptimizer.Core;

internal static class MetadataRemoval
{
    internal static bool IsRemovablePngChunk(ReadOnlySpan<byte> chunk)
    {
        return (chunk.Slice(4, 4).SequenceEqual("tIME"u8) && chunk.Length == 19) ||
               (chunk.Slice(4, 4).SequenceEqual("tEXt"u8) && chunk.Length >= 20 &&
                chunk.Slice(8, 8).SequenceEqual("Comment\0"u8));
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
                if (marker == 0xfe)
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
