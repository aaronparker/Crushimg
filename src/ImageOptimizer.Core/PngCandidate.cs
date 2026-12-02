using System.Buffers.Binary;

namespace ImageOptimizer.Core;

internal static class PngCandidate
{
    internal static byte[]? RestoreOriginalChunks(byte[] original, byte[] candidate)
    {
        List<byte[]>? first = ReadChunks(original);
        List<byte[]>? second = ReadChunks(candidate);
        if (first is null || second is null ||
            !first[0].AsSpan().SequenceEqual(second[0]) ||
            !ChunksEqual(first, second, "PLTE"u8) || !ChunksEqual(first, second, "tRNS"u8))
        {
            return null;
        }

        List<byte[]> data = second.Where(chunk => chunk.AsSpan(4, 4).SequenceEqual("IDAT"u8)).ToList();
        if (data.Count == 0)
        {
            return null;
        }

        using MemoryStream output = new();
        output.Write(original.AsSpan(0, 8));
        bool replaced = false;
        foreach (byte[] chunk in first)
        {
            if (chunk.AsSpan(4, 4).SequenceEqual("IDAT"u8))
            {
                if (!replaced)
                {
                    foreach (byte[] imageData in data)
                    {
                        output.Write(imageData);
                    }

                    replaced = true;
                }
            }
            else
            {
                output.Write(chunk);
            }
        }

        return replaced ? output.ToArray() : null;
    }

    private static bool ChunksEqual(List<byte[]> first, List<byte[]> second, ReadOnlySpan<byte> type)
    {
        byte[] chunkType = type.ToArray();
        byte[][] left = first.Where(chunk => chunk.AsSpan(4, 4).SequenceEqual(chunkType)).ToArray();
        byte[][] right = second.Where(chunk => chunk.AsSpan(4, 4).SequenceEqual(chunkType)).ToArray();
        return left.Length == right.Length && left.Zip(right).All(pair => pair.First.AsSpan().SequenceEqual(pair.Second));
    }

    private static List<byte[]>? ReadChunks(ReadOnlySpan<byte> data)
    {
        if (data.Length < 20 || !data[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
        {
            return null;
        }

        List<byte[]> chunks = [];
        int offset = 8;
        while (offset <= data.Length - 12)
        {
            uint size = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(offset, 4));
            if (size > data.Length - offset - 12)
            {
                return null;
            }

            int total = checked((int)size + 12);
            byte[] chunk = data.Slice(offset, total).ToArray();
            chunks.Add(chunk);
            offset += total;
            if (chunk.AsSpan(4, 4).SequenceEqual("IEND"u8))
            {
                return offset == data.Length && chunks[0].AsSpan(4, 4).SequenceEqual("IHDR"u8) ? chunks : null;
            }
        }

        return null;
    }
}
