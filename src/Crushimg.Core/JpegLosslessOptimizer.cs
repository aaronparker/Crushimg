using System.Buffers.Binary;
using ImageMagick.ImageOptimizers;

namespace ImageOptimizer.Core;

internal static class JpegLosslessOptimizer
{
    internal static byte[] Optimize(byte[] original, CancellationToken cancellationToken)
    {
        byte[] best = original;
        foreach (bool progressive in new[] { false, true })
        {
            cancellationToken.ThrowIfCancellationRequested();
            using MemoryStream stream = new();
            stream.Write(original);
            stream.Position = 0;
            JpegOptimizer optimizer = new() { Progressive = progressive };
            if (!optimizer.LosslessCompress(stream))
            {
                continue;
            }

            byte[]? candidate = RestoreHeaderMetadata(original, stream.ToArray());
            if (candidate is null || candidate.Length >= best.Length)
            {
                continue;
            }

            CandidateVerificationResult verification = CandidateVerifier.Verify(original, candidate, ImageFormat.Jpeg,
                MetadataPolicy.Preserve, cancellationToken, OptimizationPreset.Lossless);
            if (verification.Accepted)
            {
                best = candidate;
            }
        }

        return best;
    }

    private static byte[]? RestoreHeaderMetadata(byte[] original, byte[] encoded)
    {
        if (!TryReadHeader(original, out List<(int Start, int Length, bool Metadata)> sourceSegments, out _) ||
            !TryReadHeader(encoded, out List<(int Start, int Length, bool Metadata)> encodedSegments, out int scanStart))
        {
            return null;
        }

        using MemoryStream output = new();
        output.Write(encoded.AsSpan(0, 2));
        foreach ((int start, int length, bool metadata) in sourceSegments)
        {
            if (metadata)
            {
                output.Write(original.AsSpan(start, length));
            }
        }

        foreach ((int start, int length, bool metadata) in encodedSegments)
        {
            if (!metadata)
            {
                output.Write(encoded.AsSpan(start, length));
            }
        }

        output.Write(encoded.AsSpan(scanStart));
        return output.ToArray();
    }

    private static bool TryReadHeader(byte[] jpeg, out List<(int Start, int Length, bool Metadata)> segments,
        out int scanStart)
    {
        segments = [];
        scanStart = 0;
        if (jpeg.Length < 4 || jpeg[0] != 0xff || jpeg[1] != 0xd8)
        {
            return false;
        }

        int position = 2;
        while (position < jpeg.Length)
        {
            int start = position;
            if (jpeg[position++] != 0xff)
            {
                return false;
            }

            while (position < jpeg.Length && jpeg[position] == 0xff)
            {
                position++;
            }

            if (position >= jpeg.Length)
            {
                return false;
            }

            byte marker = jpeg[position++];
            if (marker == 0xda)
            {
                scanStart = start;
                return true;
            }

            if (position > jpeg.Length - 2)
            {
                return false;
            }

            int length = BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(position, 2));
            if (length < 2 || length > jpeg.Length - position)
            {
                return false;
            }

            position += length;
            segments.Add((start, position - start, marker is >= 0xe0 and <= 0xef or 0xfe));
        }

        return false;
    }
}
