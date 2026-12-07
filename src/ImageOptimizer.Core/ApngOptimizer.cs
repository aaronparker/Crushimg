using System.Buffers.Binary;
using System.Text;
using ImageMagick;
using ImageMagick.Formats;

namespace ImageOptimizer.Core;

internal static class ApngOptimizer
{
    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];

    internal static bool IsApng(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8 || !data[..8].SequenceEqual(Signature))
        {
            return false;
        }

        int offset = 8;
        while (offset <= data.Length - 12)
        {
            uint size = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(offset, 4));
            if (size > data.Length - offset - 12)
            {
                return false;
            }

            ReadOnlySpan<byte> type = data.Slice(offset + 4, 4);
            if (type.SequenceEqual("acTL"u8) || type.SequenceEqual("fcTL"u8) || type.SequenceEqual("fdAT"u8))
            {
                return true;
            }

            offset += checked((int)size + 12);
            if (type.SequenceEqual("IEND"u8))
            {
                break;
            }
        }

        return false;
    }

    internal static bool TryOptimize(byte[] original, MetadataPolicy policy, OptimizationPreset preset,
        CancellationToken cancellationToken, out byte[]? candidate, out OptimizationStatus failureStatus, out string failureDetail)
    {
        candidate = null;
        failureStatus = OptimizationStatus.Unverifiable;
        failureDetail = "VerifyStructure";
        if (!TryParse(original, out Apng? input) || input is null)
        {
            failureStatus = OptimizationStatus.Failed;
            failureDetail = "Invalid";
            return false;
        }

        ulong canvasPixels = (ulong)input.Width * input.Height;
        ulong decodedBudget = ImageSizeLimits.MaxAggregatePixels;
        ulong frameCount = (ulong)input.Frames.Count;
        if (canvasPixels == 0 || canvasPixels > (ulong)ImageSizeLimits.MaxPixels ||
            frameCount > decodedBudget / canvasPixels ||
            (input.HasFallback && frameCount + 1UL > decodedBudget / canvasPixels))
        {
            failureStatus = OptimizationStatus.Unsupported;
            failureDetail = "Limit";
            return false;
        }

        List<byte[]> encodedImages = [];
        try
        {
            foreach (ImageData imageData in input.Images)
            {
                cancellationToken.ThrowIfCancellationRequested();
                byte[] staticPng = BuildStaticPng(input, imageData, input.Chunks);
                byte[] encoded = OptimizePng(staticPng, policy, preset, cancellationToken);
                if (!TryReadPng(encoded, out PngChunk[] chunks) ||
                    !chunks.Where(chunk => chunk.Type == "IDAT").SelectMany(chunk => chunk.Payload).Any())
                {
                    return false;
                }

                encodedImages.Add(chunks.Where(chunk => chunk.Type == "IDAT")
                    .SelectMany(chunk => chunk.Payload).ToArray());
            }

            cancellationToken.ThrowIfCancellationRequested();
            candidate = Rebuild(input, encodedImages, policy);
            if (!TryParse(candidate, out Apng? rebuilt) || rebuilt is null)
            {
                candidate = null;
                failureDetail = "VerifyStructure";
                return false;
            }

            if (!SameContainerStructure(input, rebuilt, policy))
            {
                candidate = null;
                failureDetail = "VerifyMetadata";
                return false;
            }

            if (!VerifyImages(input, rebuilt, policy, preset, cancellationToken))
            {
                candidate = null;
                failureDetail = "VerifyPixels";
                return false;
            }

            failureStatus = OptimizationStatus.Unverifiable;
            failureDetail = "VerifyPixels";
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

    private static byte[] OptimizePng(byte[] original, MetadataPolicy policy, OptimizationPreset preset,
        CancellationToken cancellationToken)
    {
        byte[] encodingInput = policy == MetadataPolicy.RemoveNonessential
            ? MetadataRemoval.Remove(original, ImageFormat.Png, out _)
            : original;
        if (preset == OptimizationPreset.Lossless)
        {
            using MemoryStream output = new();
            output.Write(encodingInput);
            output.Position = 0;
            new ImageMagick.ImageOptimizer().LosslessCompress(output);
            byte[]? restored = PngCandidate.RestoreOriginalChunks(encodingInput, output.ToArray());
            return restored ?? encodingInput;
        }

        if (!PngCandidate.SupportsLossyEncoding(encodingInput))
        {
            return encodingInput;
        }

        using MagickImage image = new(encodingInput, MagickFormat.Png);
        cancellationToken.ThrowIfCancellationRequested();
        image.Quantize(new QuantizeSettings { Colors = preset == OptimizationPreset.HighQuality ? 256u : 128u });
        byte[]? sameStructure = EncodePngWithSourceType(image, encodingInput);
        byte[]? candidate = sameStructure is null ? null : PngCandidate.RestoreOriginalChunks(encodingInput, sameStructure);
        if (candidate is null)
        {
            candidate = PngCandidate.RestoreMetadataForPalette(encodingInput,
                image.ToByteArray(new PngWriteDefines { ColorType = ColorType.Palette }));
        }

        return candidate ?? encodingInput;
    }

    private static byte[]? EncodePngWithSourceType(MagickImage image, byte[] original)
    {
        if (original.Length < 29)
        {
            return null;
        }

        ColorType? colorType = original[25] switch
        {
            0 => ColorType.Grayscale,
            2 => ColorType.TrueColor,
            3 => ColorType.Palette,
            4 => ColorType.GrayscaleAlpha,
            6 => ColorType.TrueColorAlpha,
            _ => null
        };
        return colorType is null ? null : image.ToByteArray(new PngWriteDefines
        {
            BitDepth = original[24],
            ColorType = colorType,
            PreserveColorMap = colorType == ColorType.Palette
        });
    }

    private static byte[] BuildStaticPng(Apng source, ImageData image, IReadOnlyList<PngChunk> chunks)
    {
        byte[] header = chunks[0].Payload.ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(header, image.Width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), image.Height);
        using MemoryStream output = new();
        output.Write(Signature);
        WriteChunk(output, "IHDR", header);
        foreach (int index in source.GlobalChunkIndices)
        {
            PngChunk chunk = chunks[index];
            if (chunk.Type != "IHDR")
            {
                WriteChunk(output, chunk.Type, chunk.Payload);
            }
        }

        WriteChunk(output, "IDAT", image.CompressedData);
        WriteChunk(output, "IEND", []);
        return output.ToArray();
    }

    private static byte[] Rebuild(Apng source, IReadOnlyList<byte[]> imageData, MetadataPolicy policy)
    {
        Dictionary<int, byte[]> replacements = [];
        HashSet<int> remove = [];
        for (int imageIndex = 0; imageIndex < source.Images.Count; imageIndex++)
        {
            ImageData image = source.Images[imageIndex];
            int first = image.DataChunkIndices[0];
            replacements[first] = imageData[imageIndex];
            remove.UnionWith(image.DataChunkIndices.Skip(1));
        }

        using MemoryStream output = new();
        output.Write(Signature);
        uint sequence = 0;
        for (int index = 0; index < source.Chunks.Length; index++)
        {
            if (remove.Contains(index))
            {
                continue;
            }

            PngChunk chunk = source.Chunks[index];
            if (policy == MetadataPolicy.RemoveNonessential && chunk.Type is not ("IHDR" or "PLTE" or "IDAT" or
                "IEND" or "acTL" or "fcTL" or "fdAT" or "tRNS") &&
                MetadataRemoval.IsRemovablePngChunk(chunk.Raw))
            {
                continue;
            }

            if (chunk.Type == "fcTL")
            {
                byte[] control = chunk.Payload.ToArray();
                BinaryPrimitives.WriteUInt32BigEndian(control, sequence++);
                WriteChunk(output, chunk.Type, control);
            }
            else if (chunk.Type == "fdAT")
            {
                byte[] payload = new byte[replacements[index].Length + 4];
                BinaryPrimitives.WriteUInt32BigEndian(payload, sequence++);
                replacements[index].CopyTo(payload, 4);
                WriteChunk(output, chunk.Type, payload);
            }
            else if (chunk.Type == "IDAT" && replacements.TryGetValue(index, out byte[]? data))
            {
                WriteChunk(output, "IDAT", data);
            }
            else
            {
                output.Write(chunk.Raw);
            }
        }

        return output.ToArray();
    }

    private static bool VerifyImages(Apng original, Apng candidate, MetadataPolicy policy,
        OptimizationPreset preset, CancellationToken cancellationToken)
    {
        for (int index = 0; index < original.Images.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte[] first = BuildStaticPng(original, original.Images[index], original.Chunks);
            byte[] second = BuildStaticPng(candidate, candidate.Images[index], candidate.Chunks);
            byte[] reference = policy == MetadataPolicy.RemoveNonessential
                ? MetadataRemoval.Remove(first, ImageFormat.Png, out _)
                : first;
            CandidateVerificationResult verification = CandidateVerifier.Verify(reference, second, ImageFormat.Png,
                MetadataPolicy.Preserve, cancellationToken, preset);
            if (!verification.Accepted)
            {
                return false;
            }
        }

        return true;
    }

    private static bool SameContainerStructure(Apng first, Apng second, MetadataPolicy policy)
    {
        if (first.Width != second.Width || first.Height != second.Height ||
            first.HasFallback != second.HasFallback || first.Frames.Count != second.Frames.Count ||
            first.Images.Count != second.Images.Count || first.AnimationControl is null ||
            second.AnimationControl is null ||
            !first.AnimationControl.AsSpan().SequenceEqual(second.AnimationControl))
        {
            return false;
        }

        for (int index = 0; index < first.Frames.Count; index++)
        {
            if (!first.Frames[index].Control.AsSpan(4).SequenceEqual(second.Frames[index].Control.AsSpan(4)))
            {
                return false;
            }
        }

        List<byte[]> before = first.Chunks.Where(chunk => !IsVariableChunk(chunk.Type))
            .Select(chunk => chunk.Raw).ToList();
        List<byte[]> after = second.Chunks.Where(chunk => !IsVariableChunk(chunk.Type))
            .Select(chunk => chunk.Raw).ToList();
        if (policy == MetadataPolicy.RemoveNonessential)
        {
            before = before.Where(raw => !IsRemovableMetadata(raw)).ToList();
            after = after.Where(raw => !IsRemovableMetadata(raw)).ToList();
        }

        return before.Count == after.Count &&
            before.Zip(after).All(pair => pair.First.AsSpan().SequenceEqual(pair.Second));
    }

    private static bool IsVariableChunk(string type) =>
        type is "IDAT" or "fdAT" or "fcTL" or "acTL";

    private static bool IsRemovableMetadata(byte[] raw) =>
        raw.Length >= 12 && MetadataRemoval.IsRemovablePngChunk(raw);

    private static bool TryParse(byte[] data, out Apng? apng)
    {
        apng = null;
        if (!TryReadPng(data, out PngChunk[] chunks) || chunks.Length < 5 ||
            chunks[0].Type != "IHDR" || chunks[0].Payload.Length != 13)
        {
            return false;
        }

        uint width = BinaryPrimitives.ReadUInt32BigEndian(chunks[0].Payload);
        uint height = BinaryPrimitives.ReadUInt32BigEndian(chunks[0].Payload.AsSpan(4));
        uint bitDepth = chunks[0].Payload[8];
        byte colorType = chunks[0].Payload[9];
        if (width == 0 || height == 0 || chunks[0].Payload[10] != 0 ||
            chunks[0].Payload[11] != 0 || chunks[0].Payload[12] > 1 ||
            !ValidPngDepth(colorType, bitDepth))
        {
            return false;
        }

        int animationControlCount = 0;
        int animationControlIndex = -1;
        uint declaredFrameCount = 0;
        bool seenData = false;
        bool dataEnded = false;
        bool seenEnd = false;
        int firstDataIndex = -1;
        int firstFrameIndex = -1;
        uint expectedSequence = 0;
        List<Frame> frames = [];
        List<int> globalChunkIndices = [];
        List<int> defaultDataIndices = [];
        MemoryStream? defaultData = null;
        Frame? activeFrame = null;

        for (int index = 0; index < chunks.Length; index++)
        {
            PngChunk chunk = chunks[index];
            if (index > 0 && chunk.Type == "IHDR")
            {
                return false;
            }

            if (chunk.Type == "IHDR")
            {
                continue;
            }

            if (chunk.Type == "IEND")
            {
                seenEnd = chunk.Payload.Length == 0 && index == chunks.Length - 1;
                break;
            }

            if (chunk.Type == "acTL")
            {
                animationControlCount++;
                if (animationControlCount != 1 || seenData || chunk.Payload.Length != 8)
                {
                    return false;
                }

                declaredFrameCount = BinaryPrimitives.ReadUInt32BigEndian(chunk.Payload);
                if (declaredFrameCount == 0)
                {
                    return false;
                }

                animationControlIndex = index;
                continue;
            }

            if (chunk.Type == "fcTL")
            {
                if (animationControlCount != 1 || chunk.Payload.Length != 26 ||
                    BinaryPrimitives.ReadUInt32BigEndian(chunk.Payload) != expectedSequence++)
                {
                    return false;
                }

                if (activeFrame is not null && activeFrame.DataChunkIndices.Count == 0)
                {
                    return false;
                }

                uint frameWidth = BinaryPrimitives.ReadUInt32BigEndian(chunk.Payload.AsSpan(4));
                uint frameHeight = BinaryPrimitives.ReadUInt32BigEndian(chunk.Payload.AsSpan(8));
                uint x = BinaryPrimitives.ReadUInt32BigEndian(chunk.Payload.AsSpan(12));
                uint y = BinaryPrimitives.ReadUInt32BigEndian(chunk.Payload.AsSpan(16));
                if (frameWidth == 0 || frameHeight == 0 || frames.Count == 0 && chunk.Payload[24] == 2 ||
                    (ulong)x + frameWidth > width ||
                    (ulong)y + frameHeight > height || chunk.Payload[24] > 2 || chunk.Payload[25] > 1)
                {
                    return false;
                }

                activeFrame = new Frame(chunk.Payload, frameWidth, frameHeight);
                frames.Add(activeFrame);
                firstFrameIndex = firstFrameIndex < 0 ? index : firstFrameIndex;
                continue;
            }

            if (chunk.Type == "IDAT")
            {
                if (dataEnded || animationControlCount != 1 || firstDataIndex < 0 && index <= animationControlIndex)
                {
                    return false;
                }

                if (!seenData)
                {
                    firstDataIndex = index;
                    defaultData = new MemoryStream();
                }

                seenData = true;
                if (activeFrame is not null && firstFrameIndex < firstDataIndex)
                {
                    activeFrame.DataChunkIndices.Add(index);
                    activeFrame.Data.Write(chunk.Payload);
                }
                else
                {
                    defaultDataIndices.Add(index);
                    defaultData!.Write(chunk.Payload);
                }

                continue;
            }

            if (chunk.Type == "fdAT")
            {
                if (activeFrame is null || activeFrame.DataChunkIndices.Any(i => chunks[i].Type == "IDAT") ||
                    chunk.Payload.Length < 5 ||
                    BinaryPrimitives.ReadUInt32BigEndian(chunk.Payload) != expectedSequence++)
                {
                    return false;
                }

                activeFrame.DataChunkIndices.Add(index);
                activeFrame.Data.Write(chunk.Payload.AsSpan(4));
                continue;
            }

            if (seenData)
            {
                dataEnded = true;
            }

            if (chunk.Type is "PLTE" or "tRNS" or "cHRM" or "gAMA" or "iCCP" or "sBIT" or "sRGB" or
                "bKGD" or "hIST" or "pHYs" or "sPLT" or "tIME" or "iTXt" or "tEXt" or "zTXt" or
                "eXIf" or "cICP" or "mDCv" or "cLLi" ||
                IsSafeToCopyAncillary(chunk.Type))
            {
                if (!seenData)
                {
                    globalChunkIndices.Add(index);
                }
            }
            else
            {
                return false;
            }
        }

        if (animationControlCount != 1 || animationControlIndex < 0 || !seenData || !seenEnd ||
            frames.Count != declaredFrameCount || frames.Any(frame => frame.DataChunkIndices.Count == 0))
        {
            return false;
        }

        bool hasFallback = firstFrameIndex > firstDataIndex;
        if (hasFallback && defaultDataIndices.Count == 0 || !hasFallback &&
            (defaultDataIndices.Count != 0 || frames[0].DataChunkIndices.Any(i => chunks[i].Type != "IDAT")))
        {
            return false;
        }

        List<ImageData> images = [];
        if (hasFallback)
        {
            images.Add(new ImageData(width, height, defaultData!.ToArray(), defaultDataIndices));
        }

        foreach (Frame frame in frames)
        {
            images.Add(new ImageData(frame.Width, frame.Height, frame.Data.ToArray(), frame.DataChunkIndices));
        }

        byte[]? actl = chunks[animationControlIndex].Payload;
        apng = new Apng(chunks, width, height, frames, images, hasFallback, actl, globalChunkIndices);
        return true;
    }

    private static bool TryReadPng(byte[] data, out PngChunk[] chunks)
    {
        chunks = [];
        if (data.Length < 45 || !data.AsSpan(0, 8).SequenceEqual(Signature))
        {
            return false;
        }

        List<PngChunk> result = [];
        int offset = 8;
        while (offset <= data.Length - 12)
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));
            if (length > data.Length - offset - 12)
            {
                return false;
            }

            int total = checked((int)length + 12);
            ReadOnlySpan<byte> raw = data.AsSpan(offset, total);
            if (PngCrc(raw.Slice(4, total - 8)) != BinaryPrimitives.ReadUInt32BigEndian(raw[^4..]))
            {
                return false;
            }

            string type = Encoding.ASCII.GetString(raw.Slice(4, 4));
            if (type.Length != 4 || type.Any(ch => !char.IsAsciiLetter(ch)))
            {
                return false;
            }

            result.Add(new PngChunk(type, raw.Slice(8, (int)length).ToArray(), raw.ToArray()));
            offset += total;
            if (type == "IEND")
            {
                if (length != 0 || offset != data.Length)
                {
                    return false;
                }

                chunks = result.ToArray();
                return true;
            }
        }

        return false;
    }

    private static bool ValidPngDepth(byte colorType, uint depth) => colorType switch
    {
        0 => depth is 1 or 2 or 4 or 8 or 16,
        2 or 4 or 6 => depth is 8 or 16,
        3 => depth is 1 or 2 or 4 or 8,
        _ => false
    };

    private static bool IsSafeToCopyAncillary(string type)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(type);
        return bytes[0] is >= (byte)'a' and <= (byte)'z' &&
            bytes[2] is >= (byte)'A' and <= (byte)'Z' &&
            bytes[3] is >= (byte)'a' and <= (byte)'z';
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

    private static void WriteChunk(Stream stream, string type, byte[] payload)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, checked((uint)payload.Length));
        stream.Write(length);
        byte[] typeBytes = Encoding.ASCII.GetBytes(type);
        stream.Write(typeBytes);
        stream.Write(payload);
        uint crc = PngCrc(typeBytes.Concat(payload).ToArray());
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        stream.Write(crcBytes);
    }

    private sealed record PngChunk(string Type, byte[] Payload, byte[] Raw);

    private sealed class Frame(byte[] control, uint width, uint height)
    {
        internal byte[] Control { get; } = control;
        internal uint Width { get; } = width;
        internal uint Height { get; } = height;
        internal List<int> DataChunkIndices { get; } = [];
        internal MemoryStream Data { get; } = new();
    }

    private sealed record ImageData(uint Width, uint Height, byte[] CompressedData, List<int> DataChunkIndices);

    private sealed record Apng(PngChunk[] Chunks, uint Width, uint Height, List<Frame> Frames,
        List<ImageData> Images, bool HasFallback, byte[]? AnimationControl, List<int> GlobalChunkIndices);
}
