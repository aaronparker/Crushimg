using System.Buffers.Binary;
using System.Text;
using ImageMagick;
using ImageMagick.Formats;

namespace ImageOptimizer.Core;

internal static class AnimatedWebPOptimizer
{
    internal static bool TryOptimize(byte[] original, MetadataPolicy policy, OptimizationPreset preset,
        CancellationToken cancellationToken, out byte[]? candidate, out OptimizationStatus failureStatus, out string failureDetail)
    {
        candidate = null;
        failureStatus = OptimizationStatus.Unverifiable;
        failureDetail = "VerifyStructure";
        if (!TryParse(original, out WebPAnimation? animation) || animation is null)
        {
            failureStatus = OptimizationStatus.Failed;
            failureDetail = "Invalid";
            return false;
        }

        ulong canvasPixels = (ulong)animation.Width * animation.Height;
        if (canvasPixels == 0 || canvasPixels > (ulong)ImageSizeLimits.MaxPixels ||
            (ulong)animation.Frames.Count > (ulong)ImageSizeLimits.MaxAggregatePixels / canvasPixels)
        {
            failureStatus = OptimizationStatus.Unsupported;
            failureDetail = "Limit";
            return false;
        }

        if (policy == MetadataPolicy.RemoveNonessential &&
            !animation.Chunks.Any(chunk => chunk.Type is "EXIF" or "XMP "))
        {
            failureStatus = OptimizationStatus.Unverifiable;
            failureDetail = "RemovalUnavailable";
            return false;
        }

        try
        {
            List<byte[]> encodedFrames = [];
            foreach (AnimationFrame frame in animation.Frames)
            {
                cancellationToken.ThrowIfCancellationRequested();
                byte[] sourceImage = BuildStaticWebP(animation, frame, frame.ImageBytes, policy);
                using MagickImage image = new(sourceImage, MagickFormat.WebP);
                cancellationToken.ThrowIfCancellationRequested();
                byte[] encoded = EncodeFrame(image, preset);
                if (!TryParseStaticWebP(encoded, out WebPChunk[] chunks) ||
                    !ExtractImageChunks(chunks, out byte[] imageChunks))
                {
                    failureDetail = "VerifyStructure";
                    return false;
                }

                byte[] candidateImage = BuildStaticWebP(animation, frame, imageChunks, policy);
                CandidateVerificationResult verification = CandidateVerifier.Verify(sourceImage, candidateImage,
                    ImageFormat.WebP, MetadataPolicy.Preserve, cancellationToken, preset);
                if (!verification.Accepted)
                {
                    failureDetail = verification.Detail switch
                    {
                        "Decoded pixel samples changed." => "VerifyPixels",
                        "Metadata or image encoding properties changed." => "VerifyMetadata",
                        "Transparency changed; the original was not changed." => "VerifyAlpha",
                        _ => "VerifyStructure"
                    };
                    return false;
                }

                encodedFrames.Add(imageChunks);
            }

            cancellationToken.ThrowIfCancellationRequested();
            candidate = Rebuild(animation, encodedFrames, policy);
            if (!TryParse(candidate, out WebPAnimation? rebuilt) || rebuilt is null ||
                !SameContainerStructure(animation, rebuilt, policy) ||
                !VerifyFrames(animation, rebuilt, policy, preset, cancellationToken))
            {
                candidate = null;
                failureDetail = "VerifyStructure";
                return false;
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is MagickException or IOException or ArgumentException or OverflowException)
        {
            candidate = null;
            failureDetail = "VerifyStructure";
            return false;
        }
    }

    private static byte[] EncodeFrame(MagickImage image, OptimizationPreset preset)
    {
        image.Quality = preset switch
        {
            OptimizationPreset.Lossless => 100,
            OptimizationPreset.HighQuality => 90,
            _ => 75
        };
        return image.ToByteArray(new WebPWriteDefines
        {
            Lossless = preset == OptimizationPreset.Lossless,
            Exact = true,
            AlphaQuality = 100,
            Method = 6
        });
    }

    private static byte[] BuildStaticWebP(WebPAnimation animation, AnimationFrame frame, byte[] imageChunks,
        MetadataPolicy policy)
    {
        using MemoryStream output = new();
        output.Write("RIFF"u8);
        WriteUInt32(output, 0);
        output.Write("WEBP"u8);
        bool includeExif = policy == MetadataPolicy.Preserve && animation.Chunks.Any(chunk => chunk.Type == "EXIF");
        bool includeXmp = policy == MetadataPolicy.Preserve && animation.Chunks.Any(chunk => chunk.Type == "XMP ");
        bool includeIcc = animation.Chunks.Any(chunk => chunk.Type == "ICCP");
        bool alpha = IsValidFrameImage(frame.ImageChunks, frame.Width, frame.Height, out bool hasAlpha) && hasAlpha;
        byte flags = (byte)((includeIcc ? 0x20 : 0) | (alpha ? 0x10 : 0) |
            (includeExif ? 0x08 : 0) | (includeXmp ? 0x04 : 0));
        WriteChunk(output, "VP8X", BuildExtendedHeader(flags, frame.Width, frame.Height));
        foreach (WebPChunk chunk in animation.Chunks.Where(chunk => chunk.Type == "ICCP"))
        {
            WriteRawChunk(output, chunk.Raw);
        }

        output.Write(imageChunks);
        if (includeExif)
        {
            foreach (WebPChunk chunk in animation.Chunks.Where(chunk => chunk.Type == "EXIF"))
            {
                WriteRawChunk(output, chunk.Raw);
            }
        }

        if (includeXmp)
        {
            foreach (WebPChunk chunk in animation.Chunks.Where(chunk => chunk.Type == "XMP "))
            {
                WriteRawChunk(output, chunk.Raw);
            }
        }

        byte[] result = output.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), checked((uint)result.Length - 8));
        return result;
    }

    private static byte[] Rebuild(WebPAnimation animation, IReadOnlyList<byte[]> frameImageChunks, MetadataPolicy policy)
    {
        using MemoryStream output = new();
        output.Write("RIFF"u8);
        WriteUInt32(output, 0);
        output.Write("WEBP"u8);
        int frameIndex = 0;
        foreach (WebPChunk chunk in animation.Chunks)
        {
            if (policy == MetadataPolicy.RemoveNonessential && chunk.Type is "EXIF" or "XMP ")
            {
                continue;
            }

            if (chunk.Type == "VP8X" && policy == MetadataPolicy.RemoveNonessential)
            {
                byte[] header = chunk.Payload.ToArray();
                header[0] &= 0xf3;
                WriteChunk(output, "VP8X", header);
            }
            else if (chunk.Type == "ANMF")
            {
                byte[] payload = new byte[16 + frameImageChunks[frameIndex].Length];
                chunk.Payload.AsSpan(0, 16).CopyTo(payload);
                frameImageChunks[frameIndex++].CopyTo(payload, 16);
                WriteChunk(output, "ANMF", payload);
            }
            else
            {
                WriteRawChunk(output, chunk.Raw);
            }
        }

        byte[] result = output.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), checked((uint)result.Length - 8));
        return result;
    }

    private static bool VerifyFrames(WebPAnimation original, WebPAnimation candidate, MetadataPolicy policy,
        OptimizationPreset preset, CancellationToken cancellationToken)
    {
        if (original.Frames.Count != candidate.Frames.Count)
        {
            return false;
        }

        for (int index = 0; index < original.Frames.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte[] first = BuildStaticWebP(original, original.Frames[index],
                original.Frames[index].ImageBytes, policy);
            byte[] second = BuildStaticWebP(candidate, candidate.Frames[index],
                candidate.Frames[index].ImageBytes, policy);
            if (!CandidateVerifier.Verify(first, second, ImageFormat.WebP, MetadataPolicy.Preserve,
                cancellationToken, preset).Accepted)
            {
                return false;
            }
        }

        return true;
    }

    private static bool SameContainerStructure(WebPAnimation first, WebPAnimation second, MetadataPolicy policy)
    {
        if (first.Width != second.Width || first.Height != second.Height ||
            first.Frames.Count != second.Frames.Count ||
            !first.AnimationControl.AsSpan().SequenceEqual(second.AnimationControl))
        {
            return false;
        }

        for (int index = 0; index < first.Frames.Count; index++)
        {
            if (!first.Frames[index].Control.AsSpan().SequenceEqual(second.Frames[index].Control) ||
                first.Frames[index].Width != second.Frames[index].Width ||
                first.Frames[index].Height != second.Frames[index].Height)
            {
                return false;
            }
        }

        List<byte[]> before = first.Chunks.Where(chunk => chunk.Type != "ANMF" &&
            !(policy == MetadataPolicy.RemoveNonessential && chunk.Type is "EXIF" or "XMP "))
            .Select(chunk => chunk.Raw).ToList();
        List<byte[]> after = second.Chunks.Where(chunk => chunk.Type != "ANMF")
            .Select(chunk => chunk.Raw).ToList();
        if (policy == MetadataPolicy.RemoveNonessential)
        {
            byte[] originalHeader = before[0].ToArray();
            byte[] candidateHeader = after[0].ToArray();
            if (originalHeader.Length != candidateHeader.Length)
            {
                return false;
            }

            originalHeader[8] &= 0xf3;
            if (!originalHeader.AsSpan().SequenceEqual(candidateHeader))
            {
                return false;
            }

            before[0] = candidateHeader;
        }

        return before.Count == after.Count &&
            before.Zip(after).All(pair => pair.First.AsSpan().SequenceEqual(pair.Second));
    }

    private static bool TryParse(byte[] data, out WebPAnimation? animation)
    {
        animation = null;
        if (!TryReadChunks(data, out WebPChunk[] chunks) || chunks.Length < 3 ||
            chunks[0].Type != "VP8X" || chunks[0].Payload.Length != 10 ||
            (chunks[0].Payload[0] & 0xc1) != 0 || (chunks[0].Payload[0] & 0x02) == 0 ||
            chunks[0].Payload[1] != 0 || chunks[0].Payload[2] != 0 || chunks[0].Payload[3] != 0)
        {
            return false;
        }

        byte flags = chunks[0].Payload[0];
        uint width = ReadUInt24(chunks[0].Payload.AsSpan(4, 3)) + 1;
        uint height = ReadUInt24(chunks[0].Payload.AsSpan(7, 3)) + 1;
        if (width == 0 || height == 0)
        {
            return false;
        }

        int animationControlCount = 0;
        byte[]? animationControl = null;
        List<AnimationFrame> frames = [];
        HashSet<string> metadata = [];
        bool seenFrame = false;
        bool hasAlpha = false;
        foreach (WebPChunk chunk in chunks)
        {
            if (chunk.Type == "VP8X")
            {
                continue;
            }

            if (chunk.Type == "ANIM")
            {
                animationControlCount++;
                if (animationControlCount != 1 || seenFrame || chunk.Payload.Length != 6)
                {
                    return false;
                }

                animationControl = chunk.Payload;
            }
            else if (chunk.Type == "ANMF")
            {
                if (animationControl is null || chunk.Payload.Length < 16)
                {
                    return false;
                }

                uint x = ReadUInt24(chunk.Payload.AsSpan(0, 3)) * 2;
                uint y = ReadUInt24(chunk.Payload.AsSpan(3, 3)) * 2;
                uint frameWidth = ReadUInt24(chunk.Payload.AsSpan(6, 3)) + 1;
                uint frameHeight = ReadUInt24(chunk.Payload.AsSpan(9, 3)) + 1;
                byte frameFlags = chunk.Payload[15];
                if ((ulong)x + frameWidth > width || (ulong)y + frameHeight > height ||
                    (frameFlags & 0xfc) != 0 ||
                    !TryReadNestedChunks(chunk.Payload.AsSpan(16), out WebPChunk[] imageChunks) ||
                    !IsValidFrameImage(imageChunks, frameWidth, frameHeight, out bool frameHasAlpha))
                {
                    return false;
                }

                seenFrame = true;
                hasAlpha |= frameHasAlpha;
                byte[] control = chunk.Payload.AsSpan(0, 16).ToArray();
                frames.Add(new AnimationFrame(chunk, control, frameWidth, frameHeight, imageChunks));
            }
            else if (chunk.Type is "ICCP" or "EXIF" or "XMP ")
            {
                if (!metadata.Add(chunk.Type) || !seenValidMetadataPosition(chunk, chunks))
                {
                    return false;
                }
            }
            else
            {
                return false;
            }
        }

        if (animationControlCount != 1 || animationControl is null || frames.Count == 0 ||
            ((flags & 0x20) != 0) != metadata.Contains("ICCP") ||
            ((flags & 0x08) != 0) != metadata.Contains("EXIF") ||
            ((flags & 0x04) != 0) != metadata.Contains("XMP ") ||
            ((flags & 0x10) != 0) != hasAlpha)
        {
            return false;
        }

        animation = new WebPAnimation(chunks, width, height, animationControl, frames);
        return true;
    }

    private static bool seenValidMetadataPosition(WebPChunk chunk, WebPChunk[] chunks)
    {
        int index = Array.IndexOf(chunks, chunk);
        int lastFrame = Array.FindLastIndex(chunks, item => item.Type == "ANMF");
        return chunk.Type == "ICCP" ? index < Array.FindIndex(chunks, item => item.Type == "ANIM") :
            index > lastFrame;
    }

    private static bool IsValidFrameImage(WebPChunk[] chunks, uint expectedWidth, uint expectedHeight,
        out bool hasAlpha)
    {
        hasAlpha = false;
        int imageCount = 0;
        bool hasLossy = false;
        bool hasLossless = false;
        uint width = 0;
        uint height = 0;
        foreach (WebPChunk chunk in chunks)
        {
            if (chunk.Type == "ALPH")
            {
                if (hasAlpha || hasLossless || hasLossy || chunk.Payload.Length < 1)
                {
                    return false;
                }

                hasAlpha = true;
            }
            else if (chunk.Type == "VP8 ")
            {
                if (imageCount++ != 0 || chunk.Payload.Length < 10 ||
                    !chunk.Payload.AsSpan(3, 3).SequenceEqual(new byte[] { 0x9d, 0x01, 0x2a }))
                {
                    return false;
                }

                hasLossy = true;
                width = (uint)(BinaryPrimitives.ReadUInt16LittleEndian(chunk.Payload.AsSpan(6, 2)) & 0x3fff);
                height = (uint)(BinaryPrimitives.ReadUInt16LittleEndian(chunk.Payload.AsSpan(8, 2)) & 0x3fff);
            }
            else if (chunk.Type == "VP8L")
            {
                if (imageCount++ != 0 || hasAlpha || chunk.Payload.Length < 5 || chunk.Payload[0] != 0x2f)
                {
                    return false;
                }

                uint bits = BinaryPrimitives.ReadUInt32LittleEndian(chunk.Payload.AsSpan(1, 4));
                if ((bits >> 29) != 0)
                {
                    return false;
                }

                hasLossless = true;
                hasAlpha = (bits & (1u << 28)) != 0;
                width = (bits & 0x3fff) + 1;
                height = ((bits >> 14) & 0x3fff) + 1;
            }
            else
            {
                return false;
            }
        }

        return imageCount == 1 && width == expectedWidth && height == expectedHeight &&
            !(hasAlpha && hasLossy && !chunks.Any(chunk => chunk.Type == "ALPH"));
    }

    private static byte[] BuildExtendedHeader(byte flags, uint width, uint height)
    {
        byte[] payload = new byte[10];
        payload[0] = flags;
        WriteUInt24(payload.AsSpan(4, 3), width - 1);
        WriteUInt24(payload.AsSpan(7, 3), height - 1);
        return payload;
    }

    private static bool ExtractImageChunks(WebPChunk[] chunks, out byte[] imageChunks)
    {
        using MemoryStream output = new();
        foreach (WebPChunk chunk in chunks)
        {
            if (chunk.Type is "VP8 " or "VP8L" or "ALPH")
            {
                WriteRawChunk(output, chunk.Raw);
            }
        }

        imageChunks = output.ToArray();
        return imageChunks.Length > 0;
    }

    private static bool TryParseStaticWebP(byte[] data, out WebPChunk[] chunks)
    {
        chunks = [];
        return TryReadChunks(data, out chunks) && chunks.Any(chunk => chunk.Type is "VP8 " or "VP8L");
    }

    private static bool TryReadChunks(byte[] data, out WebPChunk[] chunks)
    {
        chunks = [];
        if (data.Length < 20 || !data.AsSpan(0, 4).SequenceEqual("RIFF"u8) ||
            !data.AsSpan(8, 4).SequenceEqual("WEBP"u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4, 4)) != data.Length - 8)
        {
            return false;
        }

        return TryReadNestedChunks(data.AsSpan(12), out chunks);
    }

    private static bool TryReadNestedChunks(ReadOnlySpan<byte> data, out WebPChunk[] chunks)
    {
        chunks = [];
        List<WebPChunk> result = [];
        int offset = 0;
        while (offset < data.Length)
        {
            if (offset > data.Length - 8)
            {
                return false;
            }

            string type = Encoding.ASCII.GetString(data.Slice(offset, 4));
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 4, 4));
            if (size > data.Length - offset - 8 || size + (size & 1) > data.Length - offset - 8)
            {
                return false;
            }

            int total = checked(8 + (int)size + (int)(size & 1));
            if ((size & 1) != 0 && data[offset + total - 1] != 0)
            {
                return false;
            }

            byte[] raw = data.Slice(offset, total).ToArray();
            byte[] payload = data.Slice(offset + 8, (int)size).ToArray();
            result.Add(new WebPChunk(type, payload, raw));
            offset += total;
        }

        chunks = result.ToArray();
        return offset == data.Length;
    }

    private static void WriteChunk(Stream stream, string type, byte[] payload)
    {
        byte[] name = Encoding.ASCII.GetBytes(type);
        stream.Write(name);
        WriteUInt32(stream, checked((uint)payload.Length));
        stream.Write(payload);
        if ((payload.Length & 1) != 0)
        {
            stream.WriteByte(0);
        }
    }

    private static void WriteRawChunk(Stream stream, byte[] raw) => stream.Write(raw);

    private static void WriteUInt32(Stream stream, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        stream.Write(bytes);
    }

    private static uint ReadUInt24(ReadOnlySpan<byte> bytes) =>
        (uint)(bytes[0] | bytes[1] << 8 | bytes[2] << 16);

    private static void WriteUInt24(Span<byte> bytes, uint value)
    {
        bytes[0] = (byte)value;
        bytes[1] = (byte)(value >> 8);
        bytes[2] = (byte)(value >> 16);
    }

    private sealed record WebPChunk(string Type, byte[] Payload, byte[] Raw);
    private sealed record AnimationFrame(WebPChunk Chunk, byte[] Control, uint Width, uint Height, WebPChunk[] ImageChunks)
    {
        internal byte[] ImageBytes => ImageChunks.SelectMany(chunk => chunk.Raw).ToArray();
    }
    private sealed record WebPAnimation(WebPChunk[] Chunks, uint Width, uint Height, byte[] AnimationControl,
        List<AnimationFrame> Frames);
}
