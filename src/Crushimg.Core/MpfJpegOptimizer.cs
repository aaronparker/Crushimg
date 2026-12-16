using System.Buffers.Binary;
using ImageMagick;
using ImageMagick.ImageOptimizers;

namespace ImageOptimizer.Core;

internal static class MpfJpegOptimizer
{
    internal static bool HasMpf(ReadOnlySpan<byte> data)
    {
        return TryReadJpeg(data, out JpegLayout layout) && layout.MpfSegmentOffset >= 0;
    }

    internal static bool TryRemoveGainMap(byte[] original, byte[] optimized, MetadataPolicy policy,
        OptimizationPreset preset, CancellationToken cancellationToken, out byte[]? candidate)
    {
        candidate = null;
        if (policy != MetadataPolicy.RemoveNonessential ||
            !TryParse(original, out MpfContainer? source) || source is null ||
            !TryParse(optimized, out MpfContainer? result) || result is null ||
            source.Images.Count != 2 || result.Images.Count != 2 ||
            source.Images[1].Start != source.Images[0].Bytes.Length ||
            source.Images[1].Start + source.Images[1].Bytes.Length != original.Length ||
            source.Images[0].Entry.Attributes != 0x00030000 || source.Images[1].Entry.Attributes != 0 ||
            source.Images.Any(image => image.Entry.Dependency1 != 0 || image.Entry.Dependency2 != 0) ||
            !SameIndexStructure(source, result) || !SecondaryBytesMatch(source, result) ||
            !HasIsoGainMapMetadata(source.Images[0].Bytes, primary: true) ||
            !HasIsoGainMapMetadata(source.Images[1].Bytes, primary: false))
        {
            return false;
        }

        byte[] sourcePrimary = RemoveMpfSegment(source.Images[0].Bytes, source.MpfSegmentOffset, source.MpfSegmentLength);
        byte[] resultPrimary = RemoveMpfSegment(result.Images[0].Bytes, result.MpfSegmentOffset, result.MpfSegmentLength);
        CandidateVerificationResult verification = CandidateVerifier.Verify(sourcePrimary, resultPrimary, ImageFormat.Jpeg,
            policy, cancellationToken, preset);
        if (!verification.Accepted || resultPrimary.Length >= original.Length)
        {
            return false;
        }

        candidate = resultPrimary;
        return true;
    }

    private static bool HasIsoGainMapMetadata(byte[] jpeg, bool primary)
    {
        ReadOnlySpan<byte> signature = "urn:iso:std:iso:ts:21496:-1\0"u8;
        int position = 2;
        int count = 0;
        bool inScan = false;
        while (position < jpeg.Length)
        {
            if (inScan)
            {
                while (position < jpeg.Length && jpeg[position] != 0xff)
                {
                    position++;
                }
            }

            if (position >= jpeg.Length)
            {
                return false;
            }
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
            if (inScan && (marker == 0 || marker is >= 0xd0 and <= 0xd7))
            {
                continue;
            }

            inScan = false;
            if (marker == 0xd9)
            {
                return count == 1 && position == jpeg.Length;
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

            ReadOnlySpan<byte> payload = jpeg.AsSpan(position + 2, length - 2);
            if (marker == 0xe2 && payload.StartsWith(signature))
            {
                count++;
                ReadOnlySpan<byte> metadata = payload[signature.Length..];
                if (primary)
                {
                    if (metadata.Length != 4 || !metadata.SequenceEqual(new byte[4]))
                    {
                        return false;
                    }
                }
                else if (!IsSupportedGainMapMetadata(metadata))
                {
                    return false;
                }
            }

            position += length;
            inScan = marker == 0xda;
        }

        return false;
    }

    private static bool IsSupportedGainMapMetadata(ReadOnlySpan<byte> metadata)
    {
        if (metadata.Length < 5 || BinaryPrimitives.ReadUInt16BigEndian(metadata) != 0 ||
            BinaryPrimitives.ReadUInt16BigEndian(metadata[2..]) != 0 || (metadata[4] & ~0xc0) != 0)
        {
            return false;
        }

        int channels = (metadata[4] & 0x80) != 0 ? 3 : 1;
        if (metadata.Length != 21 + channels * 40)
        {
            return false;
        }

        for (int position = 9; position < metadata.Length; position += 8)
        {
            if (BinaryPrimitives.ReadUInt32BigEndian(metadata.Slice(position, 4)) == 0)
            {
                return false;
            }
        }

        ulong baseHeadroom = (ulong)BinaryPrimitives.ReadUInt32BigEndian(metadata[5..]) *
            BinaryPrimitives.ReadUInt32BigEndian(metadata[17..]);
        ulong alternateHeadroom = (ulong)BinaryPrimitives.ReadUInt32BigEndian(metadata[13..]) *
            BinaryPrimitives.ReadUInt32BigEndian(metadata[9..]);
        if (baseHeadroom > alternateHeadroom)
        {
            return false;
        }

        for (int channel = 0; channel < channels; channel++)
        {
            int offset = 21 + channel * 40;
            long minimum = (long)BinaryPrimitives.ReadInt32BigEndian(metadata[offset..]) *
                BinaryPrimitives.ReadUInt32BigEndian(metadata[(offset + 12)..]);
            long maximum = (long)BinaryPrimitives.ReadInt32BigEndian(metadata[(offset + 8)..]) *
                BinaryPrimitives.ReadUInt32BigEndian(metadata[(offset + 4)..]);
            if (minimum > maximum || BinaryPrimitives.ReadUInt32BigEndian(metadata[(offset + 16)..]) == 0)
            {
                return false;
            }
        }

        return true;
    }

    internal static bool TryOptimize(byte[] original, MetadataPolicy policy, OptimizationPreset preset,
        CancellationToken cancellationToken, out byte[]? candidate, out OptimizationStatus failureStatus, out string failureDetail)
    {
        candidate = null;
        failureStatus = OptimizationStatus.Unverifiable;
        failureDetail = "VerifyStructure";
        if (!TryParse(original, out MpfContainer? container) || container is null)
        {
            failureStatus = OptimizationStatus.Failed;
            failureDetail = "Invalid";
            return false;
        }

        long totalPixels = 0;
        cancellationToken.ThrowIfCancellationRequested();
        foreach (MpfImage image in container.Images)
        {
            cancellationToken.ThrowIfCancellationRequested();
            long pixels = (long)image.Width * image.Height;
            if (pixels <= 0 || pixels > ImageSizeLimits.MaxPixels)
            {
                failureStatus = OptimizationStatus.Unsupported;
                failureDetail = "Limit";
                return false;
            }

            totalPixels += pixels;
        }

        if (totalPixels > ImageSizeLimits.MaxAggregatePixels)
        {
            failureStatus = OptimizationStatus.Unsupported;
            failureDetail = "Limit";
            return false;
        }

        byte[] primaryWithoutIndex = RemoveMpfSegment(container.Images[0].Bytes, container.MpfSegmentOffset,
            container.MpfSegmentLength);
        byte[] encodingInput = primaryWithoutIndex;
        if (policy == MetadataPolicy.RemoveNonessential)
        {
            encodingInput = MetadataRemoval.Remove(primaryWithoutIndex, ImageFormat.Jpeg, out int removed);
            if (removed == 0)
            {
                failureDetail = "RemovalUnavailable";
                return false;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        byte[] encodedPrimary = preset == OptimizationPreset.Lossless
            ? JpegLosslessOptimizer.Optimize(encodingInput, cancellationToken)
            : EncodeJpeg(encodingInput, preset);
        CandidateVerificationResult verification = CandidateVerifier.Verify(encodingInput, encodedPrimary,
            ImageFormat.Jpeg, MetadataPolicy.Preserve, cancellationToken, preset);
        if (!verification.Accepted)
        {
            if (policy == MetadataPolicy.Preserve)
            {
                candidate = original;
                return true;
            }

            encodedPrimary = encodingInput;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (policy == MetadataPolicy.Preserve && encodedPrimary.Length >= primaryWithoutIndex.Length)
        {
            candidate = original;
            return true;
        }

        candidate = Rebuild(container, encodedPrimary);
        if (candidate.Length > ImageSizeLimits.MaxBytes ||
            !TryParse(candidate, out MpfContainer? rebuilt) || rebuilt is null ||
            !SameIndexStructure(container, rebuilt) ||
            !VerifyPrimary(encodingInput, rebuilt, preset, cancellationToken) ||
            !SecondaryBytesMatch(container, rebuilt))
        {
            candidate = null;
            failureDetail = "VerifyStructure";
            return false;
        }

        return true;
    }

    private static byte[] EncodeJpeg(byte[] input, OptimizationPreset preset)
    {
        using MemoryStream output = new();
        output.Write(input);
        output.Position = 0;
        JpegOptimizer optimizer = new();
        if (preset == OptimizationPreset.Lossless)
        {
            optimizer.LosslessCompress(output);
        }
        else
        {
            uint quality = preset == OptimizationPreset.HighQuality ? 90u : 75u;
            if (!optimizer.Compress(output, quality))
            {
                return input;
            }
        }

        return output.ToArray();
    }

    private static bool VerifyPrimary(byte[] reference, MpfContainer candidate, OptimizationPreset preset,
        CancellationToken cancellationToken)
    {
        byte[] primary = RemoveMpfSegment(candidate.Images[0].Bytes, candidate.MpfSegmentOffset,
            candidate.MpfSegmentLength);
        return CandidateVerifier.Verify(reference, primary, ImageFormat.Jpeg, MetadataPolicy.Preserve,
            cancellationToken, preset).Accepted;
    }

    private static bool SameIndexStructure(MpfContainer first, MpfContainer second)
    {
        if (first.Images.Count != second.Images.Count || first.MpfPayload.Length != second.MpfPayload.Length)
        {
            return false;
        }

        byte[] firstPayload = first.MpfPayload.ToArray();
        byte[] secondPayload = second.MpfPayload.ToArray();
        for (int index = 0; index < first.Images.Count; index++)
        {
            MpfEntry a = first.Images[index].Entry;
            MpfEntry b = second.Images[index].Entry;
            if (a.Attributes != b.Attributes || a.Dependency1 != b.Dependency1 ||
                a.Dependency2 != b.Dependency2 ||
                first.Images[index].Width != second.Images[index].Width ||
                first.Images[index].Height != second.Images[index].Height)
            {
                return false;
            }

            firstPayload.AsSpan(a.TableEntryOffset + 4, 8).Clear();
            secondPayload.AsSpan(b.TableEntryOffset + 4, 8).Clear();
        }

        return firstPayload.AsSpan().SequenceEqual(secondPayload);
    }

    private static bool SecondaryBytesMatch(MpfContainer first, MpfContainer second)
    {
        for (int index = 1; index < first.Images.Count; index++)
        {
            if (!first.Images[index].Bytes.AsSpan().SequenceEqual(second.Images[index].Bytes))
            {
                return false;
            }
        }

        return true;
    }

    private static byte[] Rebuild(MpfContainer source, byte[] primaryWithoutIndex)
    {
        int segmentLength = source.MpfSegmentLength;
        int newPrimaryLength = checked(primaryWithoutIndex.Length + segmentLength);
        int tiffBaseOffset = 10;
        int[] newStarts = new int[source.Images.Count];
        newStarts[0] = 0;
        int cursor = newPrimaryLength;
        MpfImage[] physical = source.Images.OrderBy(image => image.Start).ToArray();
        int previousEnd = physical[0].Start + checked((int)physical[0].Entry.Size);
        foreach (MpfImage image in physical.Skip(1))
        {
            int gapLength = image.Start - previousEnd;
            cursor = checked(cursor + gapLength);
            newStarts[image.EntryIndex] = cursor;
            cursor = checked(cursor + (int)image.Entry.Size);
            previousEnd = image.Start + checked((int)image.Entry.Size);
        }

        byte[] payload = source.MpfPayload.ToArray();
        foreach (MpfImage image in source.Images)
        {
            MpfEntry entry = image.Entry;
            uint size = image.EntryIndex == 0 ? checked((uint)newPrimaryLength) : entry.Size;
            uint offset = image.EntryIndex == 0 ? 0 : checked((uint)(newStarts[image.EntryIndex] - tiffBaseOffset));
            WriteUInt32(payload.AsSpan(entry.TableEntryOffset + 4, 4), size, source.LittleEndian);
            WriteUInt32(payload.AsSpan(entry.TableEntryOffset + 8, 4), offset, source.LittleEndian);
        }

        byte[] segment = new byte[segmentLength];
        segment[0] = 0xff;
        segment[1] = 0xe2;
        BinaryPrimitives.WriteUInt16BigEndian(segment.AsSpan(2, 2), checked((ushort)(payload.Length + 2)));
        payload.CopyTo(segment, 4);

        using MemoryStream output = new();
        output.Write(primaryWithoutIndex.AsSpan(0, 2));
        output.Write(segment);
        output.Write(primaryWithoutIndex.AsSpan(2));
        int emittedEnd = newPrimaryLength;
        int sourceCursor = physical[0].Start + checked((int)physical[0].Entry.Size);
        foreach (MpfImage image in physical.Skip(1))
        {
            int gapStart = sourceCursor;
            int gapLength = image.Start - sourceCursor;
            if (gapLength > 0)
            {
                output.Write(source.Original.AsSpan(gapStart, gapLength));
            }

            output.Write(image.Bytes);
            sourceCursor = image.Start + checked((int)image.Entry.Size);
            emittedEnd = sourceCursor;
        }

        if (emittedEnd < source.Original.Length)
        {
            output.Write(source.Original.AsSpan(emittedEnd));
        }

        return output.ToArray();
    }

    private static bool TryParse(byte[] data, out MpfContainer? container)
    {
        container = null;
        bool readJpeg = TryReadJpeg(data, out JpegLayout primaryLayout);
        MpfIndex? parsedIndex = null;
        bool readIndex = readJpeg && primaryLayout.MpfSegmentPayload is not null &&
            TryReadIndex(primaryLayout.MpfSegmentPayload, out parsedIndex);
        MpfIndex? index = readIndex ? parsedIndex : null;
        if (!readJpeg || primaryLayout.MpfSegmentOffset < 0 || primaryLayout.MpfSegmentPayload is null ||
            !readIndex || index is null || index.Entries.Count < 2)
        {
            return false;
        }

        int tiffBase = primaryLayout.MpfSegmentOffset + 8;
        List<MpfImage> images = [];
        for (int i = 0; i < index.Entries.Count; i++)
        {
            MpfEntry entry = index.Entries[i];
            long start = i == 0 ? 0 : (long)tiffBase + entry.DataOffset;
            long end = start + entry.Size;
            if (entry.Size < 4 || start < 0 || end > data.Length || start > int.MaxValue)
            {
                return false;
            }

            int imageStart = (int)start;
            byte[] imageBytes = data.AsSpan(imageStart, checked((int)entry.Size)).ToArray();
            if (!TryReadJpeg(imageBytes, out JpegLayout layout) || layout.EndOffset != imageBytes.Length)
            {
                return false;
            }

            uint width = layout.Width;
            uint height = layout.Height;
            if (width == 0 || height == 0 || i > 0 && layout.MpfSegmentOffset >= 0)
            {
                return false;
            }

            if (i == 0 && (imageStart != 0 || layout.EndOffset != primaryLayout.EndOffset ||
                layout.MpfSegmentOffset != primaryLayout.MpfSegmentOffset))
            {
                return false;
            }

            images.Add(new MpfImage(i, imageStart, imageBytes, entry, width, height));
        }

        if (images[0].Entry.DataOffset != 0)
        {
            return false;
        }

        MpfImage[] physical = images.OrderBy(image => image.Start).ToArray();
        if (physical[0].EntryIndex != 0)
        {
            return false;
        }

        for (int i = 1; i < physical.Length; i++)
        {
            if (physical[i - 1].Start + physical[i - 1].Entry.Size > physical[i].Start)
            {
                return false;
            }
        }

        container = new MpfContainer(data, images, index.MpfPayload, index.LittleEndian,
            primaryLayout.MpfSegmentOffset, primaryLayout.MpfSegmentLength);
        return true;
    }

    private static bool TryReadIndex(byte[] mpfPayload, out MpfIndex? index)
    {
        index = null;
        if (mpfPayload.Length < 14 || !mpfPayload.AsSpan(0, 4).SequenceEqual("MPF\0"u8))
        {
            return false;
        }

        ReadOnlySpan<byte> tiff = mpfPayload.AsSpan(4);
        bool littleEndian;
        if (tiff[..2].SequenceEqual("II"u8))
        {
            littleEndian = true;
        }
        else if (tiff[..2].SequenceEqual("MM"u8))
        {
            littleEndian = false;
        }
        else
        {
            return false;
        }

        if (ReadUInt16(tiff, 2, littleEndian) != 42)
        {
            return false;
        }

        uint ifdOffset = ReadUInt32(tiff, 4, littleEndian);
        if (ifdOffset > tiff.Length - 2)
        {
            return false;
        }

        int ifd = checked((int)ifdOffset);
        ushort count = ReadUInt16(tiff, ifd, littleEndian);
        if (count > 1024 || (long)ifd + 2 + count * 12L + 4 > tiff.Length)
        {
            return false;
        }

        uint imageCount = 0;
        int tableOffset = -1;
        int entryCount = 0;
        bool hasVersion = false;
        int cursor = ifd + 2;
        for (int i = 0; i < count; i++, cursor += 12)
        {
            ushort tag = ReadUInt16(tiff, cursor, littleEndian);
            ushort type = ReadUInt16(tiff, cursor + 2, littleEndian);
            uint values = ReadUInt32(tiff, cursor + 4, littleEndian);
            uint value = ReadUInt32(tiff, cursor + 8, littleEndian);
            if (tag == 0xb001)
            {
                if (imageCount != 0 || type != 4 || values != 1)
                {
                    return false;
                }

                imageCount = value;
            }
            else if (tag == 0xb000)
            {
                if (hasVersion || type != 7 || values != 4 ||
                    !tiff.Slice(cursor + 8, 4).SequenceEqual("0100"u8))
                {
                    return false;
                }

                hasVersion = true;
            }
            else if (tag == 0xb002)
            {
                if (tableOffset >= 0 || type != 7 || values % 16 != 0)
                {
                    return false;
                }

                entryCount = checked((int)(values / 16));
                if (value > int.MaxValue)
                {
                    return false;
                }

                tableOffset = checked((int)value);
            }
        }

        if (!hasVersion || imageCount < 2 || imageCount > 1024 || imageCount != entryCount ||
            tableOffset < 0 || (long)tableOffset + imageCount * 16L > tiff.Length)
        {
            return false;
        }

        List<MpfEntry> entries = [];
        for (int i = 0; i < entryCount; i++)
        {
            int offset = tableOffset + i * 16;
            entries.Add(new MpfEntry(ReadUInt32(tiff, offset, littleEndian),
                ReadUInt32(tiff, offset + 4, littleEndian),
                ReadUInt32(tiff, offset + 8, littleEndian),
                ReadUInt16(tiff, offset + 12, littleEndian),
                ReadUInt16(tiff, offset + 14, littleEndian),
                4 + offset));
            if (entries[^1].Dependency1 > entryCount || entries[^1].Dependency2 > entryCount)
            {
                return false;
            }
        }

        index = new MpfIndex(mpfPayload, littleEndian, entries);
        return true;
    }

    private static bool TryReadJpeg(ReadOnlySpan<byte> data, out JpegLayout layout)
    {
        layout = new JpegLayout(-1, 0, null, 0, 0, 0);
        if (data.Length < 4 || data[0] != 0xff || data[1] != 0xd8)
        {
            return false;
        }

        int offset = 2;
        bool inScan = false;
        bool sawFrame = false;
        bool sawScan = false;
        int mpfOffset = -1;
        int mpfLength = 0;
        byte[]? mpfPayload = null;
        uint width = 0;
        uint height = 0;
        while (offset < data.Length)
        {
            if (inScan)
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

            int markerStart = offset - 1;
            while (offset < data.Length && data[offset] == 0xff)
            {
                offset++;
            }

            if (offset >= data.Length)
            {
                return false;
            }

            byte marker = data[offset++];
            if (inScan && (marker == 0 || marker is >= 0xd0 and <= 0xd7))
            {
                continue;
            }

            inScan = false;
            if (marker == 0xd9)
            {
                int end = offset;
                layout = new JpegLayout(mpfOffset, mpfLength, mpfPayload, width, height, end);
                return sawFrame && sawScan;
            }

            if (marker == 0 || marker == 0xd8 || marker is >= 0xd0 and <= 0xd7 ||
                offset > data.Length - 2)
            {
                return false;
            }

            int size = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset, 2));
            if (size < 2 || size > data.Length - offset)
            {
                return false;
            }

            ReadOnlySpan<byte> segment = data.Slice(offset, size);
            int payloadLength = size - 2;
            if (marker == 0xe2 && payloadLength >= 4 && segment.Slice(2, 4).SequenceEqual("MPF\0"u8))
            {
                if (mpfOffset >= 0)
                {
                    return false;
                }

                mpfOffset = markerStart;
                mpfLength = size + 2;
                mpfPayload = segment.Slice(2, payloadLength).ToArray();
            }
            else if (marker is >= 0xc0 and <= 0xcf && marker is not (0xc4 or 0xc8 or 0xcc))
            {
                if (sawFrame || size < 8)
                {
                    return false;
                }

                sawFrame = true;
                height = BinaryPrimitives.ReadUInt16BigEndian(segment.Slice(3, 2));
                width = BinaryPrimitives.ReadUInt16BigEndian(segment.Slice(5, 2));
            }

            offset += size;
            if (marker == 0xda)
            {
                sawScan = true;
                inScan = true;
            }
        }

        return false;
    }

    private static byte[] RemoveMpfSegment(byte[] jpeg, int offset, int length)
    {
        byte[] result = new byte[jpeg.Length - length];
        jpeg.AsSpan(0, offset).CopyTo(result);
        jpeg.AsSpan(offset + length).CopyTo(result.AsSpan(offset));
        return result;
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> data, int offset, bool littleEndian) =>
        littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset, 2)) :
            BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset, 2));

    private static uint ReadUInt32(ReadOnlySpan<byte> data, int offset, bool littleEndian) =>
        littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4)) :
            BinaryPrimitives.ReadUInt32BigEndian(data.Slice(offset, 4));

    private static void WriteUInt32(Span<byte> data, uint value, bool littleEndian)
    {
        if (littleEndian)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data, value);
        }
        else
        {
            BinaryPrimitives.WriteUInt32BigEndian(data, value);
        }
    }

    private sealed record JpegLayout(int MpfSegmentOffset, int MpfSegmentLength, byte[]? MpfSegmentPayload,
        uint Width, uint Height, int EndOffset);

    private sealed record MpfEntry(uint Attributes, uint Size, uint DataOffset, ushort Dependency1,
        ushort Dependency2, int TableEntryOffset);

    private sealed record MpfImage(int EntryIndex, int Start, byte[] Bytes, MpfEntry Entry, uint Width, uint Height);

    private sealed record MpfIndex(byte[] MpfPayload, bool LittleEndian, List<MpfEntry> Entries);

    private sealed record MpfContainer(byte[] Original, List<MpfImage> Images, byte[] MpfPayload, bool LittleEndian,
        int MpfSegmentOffset, int MpfSegmentLength);
}
