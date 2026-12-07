using System.Buffers.Binary;
using System.IO.Compression;
using System.Resources;
using ImageMagick;

namespace ImageOptimizer.Core;

internal enum ImageFormat
{
    Png,
    Jpeg,
    WebP
}

internal sealed record CandidateVerificationResult(bool Accepted, string Detail);

internal static class CandidateVerifier
{
    private static readonly ResourceManager Messages = new("ImageOptimizer.Core.Messages", typeof(CandidateVerifier).Assembly);

    internal static CandidateVerificationResult Verify(byte[] original, byte[] candidate, ImageFormat format, MetadataPolicy policy)
    {
        return Verify(original, candidate, format, policy, CancellationToken.None);
    }

    internal static CandidateVerificationResult Verify(byte[] original, byte[] candidate, ImageFormat format, MetadataPolicy policy, CancellationToken cancellationToken,
        OptimizationPreset preset = OptimizationPreset.Lossless)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (policy is not MetadataPolicy.Preserve and not MetadataPolicy.RemoveNonessential ||
                original.Length > ImageSizeLimits.MaxBytes || candidate.Length > ImageSizeLimits.MaxBytes ||
                !TryInspect(original, format, out ImageStructure? before) ||
                !TryInspect(candidate, format, out ImageStructure? after))
            {
                return Rejected("VerifyStructure");
            }

            if (before.Width != after.Width || before.Height != after.Height ||
                before.Width == 0 || before.Height == 0 || (long)before.Width * before.Height > ImageSizeLimits.MaxPixels ||
                (preset == OptimizationPreset.Lossless && format == ImageFormat.WebP && !after.LosslessWebP))
            {
                return Rejected("VerifyStructure");
            }

            byte[] comparisonOriginal = policy == MetadataPolicy.RemoveNonessential
                ? MetadataRemoval.Remove(original, format, out _)
                : original;
            if (preset != OptimizationPreset.Lossless &&
                ((format == ImageFormat.Png && (!PngCandidate.SupportsLossyEncoding(comparisonOriginal) ||
                    (policy == MetadataPolicy.Preserve && before.HasPngBackground && !SameImageStructure(before.Metadata, after.Metadata)))) ||
                 (format == ImageFormat.Jpeg && (before.JpegPrecision != after.JpegPrecision ||
                    !before.JpegComponents.AsSpan().SequenceEqual(after.JpegComponents)))))
            {
                return Rejected("VerifyStructure");
            }

            if (!MetadataMatches(before.Metadata, after.Metadata, policy, preset != OptimizationPreset.Lossless, out int removed))
            {
                return Rejected("VerifyMetadata");
            }

            if (policy == MetadataPolicy.RemoveNonessential && removed == 0)
            {
                return Rejected("RemovalUnavailable");
            }

            MagickFormat magickFormat = format switch
            {
                ImageFormat.Png => MagickFormat.Png,
                ImageFormat.Jpeg => MagickFormat.Jpeg,
                ImageFormat.WebP => MagickFormat.WebP,
                _ => throw new ArgumentOutOfRangeException(nameof(format))
            };
            using MagickImage originalImage = new(comparisonOriginal, magickFormat);
            cancellationToken.ThrowIfCancellationRequested();
            using MagickImage candidateImage = new(candidate, magickFormat);
            cancellationToken.ThrowIfCancellationRequested();
            if (originalImage.Width != before.Width || originalImage.Height != before.Height ||
                candidateImage.Width != after.Width || candidateImage.Height != after.Height ||
                (preset == OptimizationPreset.Lossless && originalImage.Depth != candidateImage.Depth) ||
                originalImage.ColorSpace != candidateImage.ColorSpace ||
                originalImage.HasAlpha != candidateImage.HasAlpha || originalImage.Orientation != candidateImage.Orientation ||
                (preset == OptimizationPreset.Lossless && originalImage.ChannelCount != candidateImage.ChannelCount) ||
                originalImage.ColorSpace is not (ColorSpace.sRGB or ColorSpace.RGB or ColorSpace.Gray or ColorSpace.CMYK) ||
                originalImage.ChannelCount > 5)
            {
                return Rejected("VerifyDisplay");
            }

            PixelMapping mapping = originalImage.ColorSpace == ColorSpace.CMYK ? PixelMapping.CMYKA : PixelMapping.RGBA;
            using IPixelCollection<ushort> originalPixels = originalImage.GetPixels();
            using IPixelCollection<ushort> candidatePixels = candidateImage.GetPixels();
            for (int y = 0; y < (int)before.Height; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ushort[]? first = originalPixels.ToShortArray(0, y, before.Width, 1, mapping);
                ushort[]? second = candidatePixels.ToShortArray(0, y, before.Width, 1, mapping);
                if (first is null || second is null || first.Length != second.Length ||
                    (preset == OptimizationPreset.Lossless && !first.AsSpan().SequenceEqual(second)))
                {
                    return Rejected("VerifyPixels");
                }

                if (preset != OptimizationPreset.Lossless && originalImage.HasAlpha)
                {
                    int channels = mapping == PixelMapping.CMYKA ? 5 : 4;
                    for (int index = channels - 1; index < first.Length; index += channels)
                    {
                        if (first[index] != second[index])
                        {
                            return Rejected("VerifyAlpha");
                        }
                    }
                }
            }

            return new CandidateVerificationResult(true, Messages.GetString(preset == OptimizationPreset.Lossless ? "Verified" : "VerifiedLossy")!);
        }
        catch (Exception ex) when (ex is MagickException or ArgumentException or OverflowException or IOException)
        {
            return Rejected("VerifyStructure");
        }
    }

    private static CandidateVerificationResult Rejected(string message) => new(false, Messages.GetString(message)!);

    private static bool SameImageStructure(List<MetadataEntry> first, List<MetadataEntry> second)
    {
        byte[][] left = first.Where(entry => entry.ImageStructure).Select(entry => entry.Bytes).ToArray();
        byte[][] right = second.Where(entry => entry.ImageStructure).Select(entry => entry.Bytes).ToArray();
        return left.Length == right.Length && left.Zip(right).All(pair => pair.First.AsSpan().SequenceEqual(pair.Second));
    }

    private static bool MetadataMatches(List<MetadataEntry> original, List<MetadataEntry> candidate,
        MetadataPolicy policy, bool lossy, out int removed)
    {
        if (lossy)
        {
            original = original.Where(entry => !entry.ImageStructure).ToList();
            candidate = candidate.Where(entry => !entry.ImageStructure).ToList();
        }
        if (policy == MetadataPolicy.RemoveNonessential && candidate.Any(entry => entry.Removable))
        {
            removed = 0;
            return false;
        }

        int next = 0;
        removed = 0;
        foreach (MetadataEntry entry in original)
        {
            if (next < candidate.Count && entry.Bytes.AsSpan().SequenceEqual(candidate[next].Bytes))
            {
                next++;
            }
            else if (policy == MetadataPolicy.RemoveNonessential && entry.Removable)
            {
                removed++;
            }
            else
            {
                return false;
            }
        }

        return next == candidate.Count;
    }

    private sealed record MetadataEntry(byte[] Bytes, bool Removable, bool ImageStructure = false);

    internal static bool TryGetDimensions(byte[] data, ImageFormat format, out uint width, out uint height)
    {
        width = 0;
        height = 0;
        if (data.Length > ImageSizeLimits.MaxBytes || !TryInspect(data, format, out ImageStructure structure))
        {
            return false;
        }

        width = structure.Width;
        height = structure.Height;
        return width != 0 && height != 0 && (long)width * height <= ImageSizeLimits.MaxPixels;
    }

    private sealed class ImageStructure
    {
        public uint Width { get; set; }
        public uint Height { get; set; }
        public bool LosslessWebP { get; set; }
        public bool HasPngBackground { get; set; }
        public byte JpegPrecision { get; set; }
        public byte[] JpegComponents { get; set; } = [];
        public List<MetadataEntry> Metadata { get; } = [];
    }

    private static bool TryInspect(byte[] data, ImageFormat format, out ImageStructure structure)
    {
        structure = new ImageStructure();
        return format switch
        {
            ImageFormat.Png => InspectPng(data, structure),
            ImageFormat.Jpeg => InspectJpeg(data, structure),
            ImageFormat.WebP => InspectWebP(data, structure),
            _ => false
        };
    }

    private static bool InspectPng(ReadOnlySpan<byte> data, ImageStructure result)
    {
        if (data.Length < 45 || !data[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
        {
            return false;
        }

        int offset = 8;
        bool seenHeader = false;
        bool seenData = false;
        bool dataEnded = false;
        int expandedMetadata = 0;
        while (offset <= data.Length - 12)
        {
            uint size = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(offset, 4));
            if (size > data.Length - offset - 12)
            {
                return false;
            }

            int total = checked((int)size + 12);
            ReadOnlySpan<byte> type = data.Slice(offset + 4, 4);
            if (!CanPreservePngChunk(type))
            {
                return false;
            }

            ReadOnlySpan<byte> chunk = data.Slice(offset, total);
            if (PngCrc(chunk.Slice(4, total - 8)) != BinaryPrimitives.ReadUInt32BigEndian(chunk[^4..]))
            {
                return false;
            }

            if (!BoundCompressedPngMetadata(type, chunk.Slice(8, (int)size), ref expandedMetadata))
            {
                return false;
            }

            if (!seenHeader)
            {
                if (!type.SequenceEqual("IHDR"u8) || size != 13)
                {
                    return false;
                }

                seenHeader = true;
                result.Width = BinaryPrimitives.ReadUInt32BigEndian(chunk.Slice(8, 4));
                result.Height = BinaryPrimitives.ReadUInt32BigEndian(chunk.Slice(12, 4));
            }
            else if (type.SequenceEqual("IHDR"u8) || type.SequenceEqual("acTL"u8) ||
                     type.SequenceEqual("fcTL"u8) || type.SequenceEqual("fdAT"u8))
            {
                return false;
            }

            if (type.SequenceEqual("IDAT"u8))
            {
                if (dataEnded)
                {
                    return false;
                }

                seenData = true;
            }
            else
            {
                dataEnded |= seenData;
                result.HasPngBackground |= type.SequenceEqual("bKGD"u8);
                bool imageStructure = type.SequenceEqual("IHDR"u8) || type.SequenceEqual("PLTE"u8) ||
                    type.SequenceEqual("tRNS"u8) || type.SequenceEqual("IEND"u8);
                result.Metadata.Add(new MetadataEntry(chunk.ToArray(), MetadataRemoval.IsRemovablePngChunk(chunk), imageStructure));
            }

            offset += total;
            if (type.SequenceEqual("IEND"u8))
            {
                return size == 0 && seenData && offset == data.Length;
            }
        }

        return false;
    }

    private static bool CanPreservePngChunk(ReadOnlySpan<byte> type)
    {
        string name = System.Text.Encoding.ASCII.GetString(type);
        if (name is "IHDR" or "PLTE" or "IDAT" or "IEND" or "cHRM" or "gAMA" or "iCCP" or
            "sBIT" or "sRGB" or "bKGD" or "hIST" or "tRNS" or "pHYs" or "sPLT" or
            "tIME" or "iTXt" or "tEXt" or "zTXt" or "eXIf" or "cICP" or "mDCv" or "cLLi")
        {
            return true;
        }

        foreach (byte value in type)
        {
            if (value is not (>= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z'))
            {
                return false;
            }
        }

        // Unknown critical or unsafe-to-copy chunks may depend on the encoded IDAT bytes.
        return (type[0] & 0x20) != 0 && (type[3] & 0x20) != 0 && (type[2] & 0x20) == 0;
    }

    private static bool BoundCompressedPngMetadata(ReadOnlySpan<byte> type, ReadOnlySpan<byte> payload, ref int total)
    {
        bool profileOrText = type.SequenceEqual("iCCP"u8) || type.SequenceEqual("zTXt"u8);
        bool international = type.SequenceEqual("iTXt"u8);
        if (!profileOrText && !international)
        {
            return true;
        }

        int terminator = payload.IndexOf((byte)0);
        if (terminator is < 1 or > 79 || payload.Length < terminator + 2)
        {
            return false;
        }

        int offset = terminator + 1;
        if (profileOrText)
        {
            if (payload[offset++] != 0)
            {
                return false;
            }
        }
        else
        {
            if (payload.Length < offset + 2 || payload[offset] > 1 || payload[offset + 1] != 0)
            {
                return false;
            }

            bool compressed = payload[offset] == 1;
            offset += 2;
            for (int field = 0; field < 2; field++)
            {
                int end = payload[offset..].IndexOf((byte)0);
                if (end < 0)
                {
                    return false;
                }

                offset += end + 1;
            }

            if (!compressed)
            {
                return true;
            }
        }

        try
        {
            using MemoryStream input = new(payload[offset..].ToArray());
            using ZLibStream inflater = new(input, CompressionMode.Decompress);
            byte[] buffer = new byte[8192];
            int count;
            while ((count = inflater.Read(buffer)) != 0)
            {
                total += count;
                if (total > 4 * 1024 * 1024)
                {
                    return false;
                }
            }

            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static uint PngCrc(ReadOnlySpan<byte> data)
    {
        uint crc = 0xffffffff;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0u);
            }
        }

        return ~crc;
    }

    private static bool InspectJpeg(ReadOnlySpan<byte> data, ImageStructure result)
    {
        if (data.Length < 4 || data[0] != 0xff || data[1] != 0xd8)
        {
            return false;
        }

        int offset = 2;
        bool scan = false;
        bool sawScan = false;
        bool sawFrame = false;
        while (offset < data.Length)
        {
            if (scan)
            {
                while (offset < data.Length && data[offset] != 0xff)
                {
                    offset++;
                }
            }

            if (offset >= data.Length || data[offset++] != 0xff)
            {
                return false;
            }

            while (offset < data.Length && data[offset] == 0xff)
            {
                offset++;
            }

            if (offset >= data.Length)
            {
                return false;
            }

            byte marker = data[offset++];
            if (scan && (marker == 0 || marker is >= 0xd0 and <= 0xd7))
            {
                continue;
            }

            scan = false;
            if (marker == 0xd9)
            {
                return sawFrame && sawScan && offset == data.Length;
            }

            if (marker == 0 || marker == 0xd8 || marker is >= 0xd0 and <= 0xd7 || offset > data.Length - 2)
            {
                return false;
            }

            int size = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset, 2));
            if (size < 2 || size > data.Length - offset)
            {
                return false;
            }

            ReadOnlySpan<byte> segment = data.Slice(offset, size);
            if (marker is >= 0xe0 and <= 0xef || marker == 0xfe)
            {
                if (marker == 0xe2 && size >= 6 && segment.Slice(2, 4).SequenceEqual("MPF\0"u8))
                {
                    return false;
                }

                byte[] metadata = new byte[size + 1];
                metadata[0] = marker;
                segment.CopyTo(metadata.AsSpan(1));
                result.Metadata.Add(new MetadataEntry(metadata, MetadataRemoval.IsRemovableJpegSegment(marker, segment[2..])));
            }
            else if (marker is 0xc0 or 0xc1 or 0xc2)
            {
                if (sawFrame || size < 8)
                {
                    return false;
                }

                sawFrame = true;
                result.Height = BinaryPrimitives.ReadUInt16BigEndian(segment.Slice(3, 2));
                result.Width = BinaryPrimitives.ReadUInt16BigEndian(segment.Slice(5, 2));
                int components = segment[7];
                if (components == 0 || size != 8 + components * 3)
                {
                    return false;
                }

                result.JpegPrecision = segment[2];
                result.JpegComponents = new byte[components];
                for (int component = 0; component < components; component++)
                {
                    result.JpegComponents[component] = segment[8 + component * 3];
                }
                // Preserve sample precision and component identifiers/sampling.
                result.Metadata.Add(new MetadataEntry(segment.ToArray(), false, true));
            }
            else if (marker is not (0xc4 or 0xdb or 0xdd or 0xda))
            {
                return false;
            }

            offset += size;
            if (marker == 0xda)
            {
                scan = true;
                sawScan = true;
            }
        }

        return false;
    }

    private static bool InspectWebP(ReadOnlySpan<byte> data, ImageStructure result)
    {
        if (data.Length < 20 || !data[..4].SequenceEqual("RIFF"u8) ||
            !data.Slice(8, 4).SequenceEqual("WEBP"u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4, 4)) != data.Length - 8)
        {
            return false;
        }

        int offset = 12;
        bool seenImage = false;
        bool seenHeader = false;
        bool seenAlpha = false;
        byte flags = 0;
        uint canvasWidth = 0;
        uint canvasHeight = 0;
        HashSet<string> metadataTypes = [];
        while (offset <= data.Length - 8)
        {
            ReadOnlySpan<byte> type = data.Slice(offset, 4);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 4, 4));
            if (size > data.Length - offset - 8 || size + (size & 1) > data.Length - offset - 8)
            {
                return false;
            }

            int length = checked((int)size);
            ReadOnlySpan<byte> payload = data.Slice(offset + 8, length);
            int total = 8 + length + (length & 1);
            if ((length & 1) != 0 && data[offset + total - 1] != 0)
            {
                return false;
            }

            if (type.SequenceEqual("VP8X"u8))
            {
                if (offset != 12 || seenHeader || size != 10 || (payload[0] & 0xc3) != 0 ||
                    payload[1] != 0 || payload[2] != 0 || payload[3] != 0)
                {
                    return false;
                }

                seenHeader = true;
                flags = payload[0];
                canvasWidth = 1u + ReadUInt24(payload.Slice(4, 3));
                canvasHeight = 1u + ReadUInt24(payload.Slice(7, 3));
            }
            else if (type.SequenceEqual("VP8L"u8))
            {
                if (seenImage || seenAlpha || size < 5 || payload[0] != 0x2f)
                {
                    return false;
                }

                uint bits = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(1, 4));
                if ((bits >> 29) != 0)
                {
                    return false;
                }

                result.Width = (bits & 0x3fff) + 1;
                result.Height = ((bits >> 14) & 0x3fff) + 1;
                result.LosslessWebP = true;
                seenImage = true;
            }
            else if (type.SequenceEqual("VP8 "u8))
            {
                if (seenImage || size < 10 || !payload.Slice(3, 3).SequenceEqual(new byte[] { 0x9d, 0x01, 0x2a }))
                {
                    return false;
                }

                result.Width = (uint)(BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(6, 2)) & 0x3fff);
                result.Height = (uint)(BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(8, 2)) & 0x3fff);
                seenImage = true;
            }
            else if (type.SequenceEqual("ALPH"u8))
            {
                if (!seenHeader || seenImage || seenAlpha)
                {
                    return false;
                }

                seenAlpha = true;
            }
            else if (type.SequenceEqual("ICCP"u8) || type.SequenceEqual("EXIF"u8) || type.SequenceEqual("XMP "u8))
            {
                string key = System.Text.Encoding.ASCII.GetString(type);
                if (!seenHeader || !metadataTypes.Add(key))
                {
                    return false;
                }

                bool removable = type.SequenceEqual("EXIF"u8) || type.SequenceEqual("XMP "u8);
                result.Metadata.Add(new MetadataEntry(data.Slice(offset, total).ToArray(), removable));
            }
            else
            {
                return false;
            }

            offset += total;
        }

        return offset == data.Length && seenImage &&
               (!seenHeader || (canvasWidth == result.Width && canvasHeight == result.Height &&
                   ((flags & 0x20) != 0) == metadataTypes.Contains("ICCP") &&
                   ((flags & 0x08) != 0) == metadataTypes.Contains("EXIF") &&
                   ((flags & 0x04) != 0) == metadataTypes.Contains("XMP "))) &&
               (!seenAlpha || ((flags & 0x10) != 0));
    }

    private static uint ReadUInt24(ReadOnlySpan<byte> value) =>
        (uint)(value[0] | value[1] << 8 | value[2] << 16);
}
