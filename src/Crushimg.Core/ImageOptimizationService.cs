using System.Buffers.Binary;
using System.ComponentModel;
using System.Resources;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using ImageMagick;
using ImageMagick.Formats;
using Microsoft.Win32.SafeHandles;

namespace ImageOptimizer.Core;

/// <summary>
/// Optimizes images only when the selected preservation policy and atomic publication can be verified.
/// </summary>
public sealed class ImageOptimizationService : IImageOptimizationService
{
    private static readonly ResourceManager Messages = new("ImageOptimizer.Core.Messages", typeof(ImageOptimizationService).Assembly);
    private readonly Action? snapshotCaptured;
    private readonly IImagePublicationObserver? publicationObserver;

    public ImageOptimizationService()
    {
    }

    public ImageOptimizationService(IImagePublicationObserver publicationObserver)
    {
        this.publicationObserver = publicationObserver;
    }

    internal ImageOptimizationService(Action snapshotCaptured)
    {
        this.snapshotCaptured = snapshotCaptured;
    }

    public Task<OptimizationResult> OptimizeAsync(string path, MetadataPolicy metadataPolicy, CancellationToken cancellationToken,
        OutputOptions? outputOptions = null, OptimizationPreset preset = OptimizationPreset.Lossless)
    {
        return Task.Run(() => Optimize(path, metadataPolicy, cancellationToken, outputOptions ?? OutputOptions.Default, preset), CancellationToken.None);
    }

    private OptimizationResult Optimize(string path, MetadataPolicy metadataPolicy, CancellationToken cancellationToken, OutputOptions outputOptions,
        OptimizationPreset preset)
    {
        long length = 0;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            path = Path.GetFullPath(path);
            if (metadataPolicy is not MetadataPolicy.Preserve and not MetadataPolicy.RemoveNonessential)
            {
                return Result(OptimizationStatus.Unsupported, length, "Policy");
            }

            if (!Enum.IsDefined(preset))
            {
                return Result(OptimizationStatus.Unsupported, length, "Preset");
            }

            if (outputOptions.SaveAsNewFile && !OutputOptions.IsValidTemplate(outputOptions.FilenameTemplate))
            {
                return Result(OptimizationStatus.Failed, length, "InvalidTemplate");
            }

            string extension = Path.GetExtension(path).ToUpperInvariant();
            if (extension is not (".PNG" or ".APNG" or ".JPG" or ".JPEG" or ".MPO" or ".WEBP"))
            {
                return Result(OptimizationStatus.Unsupported, length, "Extension");
            }

            FileAttributes attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.Directory | FileAttributes.Encrypted)) != 0)
            {
                return Result(OptimizationStatus.Unsupported, length, "FileType");
            }

            TransactionalFileCommit.FileIdentity? placeholderIdentity = null;
            bool cloudPlaceholder = (attributes & FileAttributes.ReparsePoint) != 0 &&
                IsCloudPlaceholder(path, out placeholderIdentity);
            if (cloudPlaceholder && !outputOptions.SaveAsNewFile)
            {
                return Result(OptimizationStatus.Unverifiable, length, "CloudReplaceUnavailable");
            }

            if ((!outputOptions.SaveAsNewFile && (attributes & FileAttributes.ReadOnly) != 0) ||
                ((attributes & FileAttributes.ReparsePoint) != 0 && !cloudPlaceholder))
            {
                return Result(OptimizationStatus.Unsupported, length, "FileType");
            }

            using FileStream source = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            length = source.Length;
            TransactionalFileCommit.FileIdentity identity = TransactionalFileCommit.ReadIdentity(source.SafeFileHandle);
            if (identity.NumberOfLinks != 1 ||
                ((identity.Attributes & FileAttributes.ReparsePoint) != 0 && !cloudPlaceholder))
            {
                return Result(OptimizationStatus.Unsupported, length, "Links");
            }

            if (placeholderIdentity is not null &&
                (identity.VolumeSerialNumber != placeholderIdentity.VolumeSerialNumber ||
                 identity.FileIndex != placeholderIdentity.FileIndex))
            {
                return Result(OptimizationStatus.ChangedExternally, length, "Changed");
            }

            if (length <= 0 || length > ImageSizeLimits.MaxBytes)
            {
                return Result(OptimizationStatus.Unsupported, length, "Limit");
            }

            byte[] data = new byte[checked((int)length)];
            source.ReadExactly(data);
            snapshotCaptured?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();

            bool webp = extension == ".WEBP";
            bool png = extension is ".PNG" or ".APNG";
            ImageFormat imageFormat = webp ? ImageFormat.WebP : png ? ImageFormat.Png : ImageFormat.Jpeg;
            if (!webp && !png && MpfJpegOptimizer.HasMpf(data))
            {
                if (!MpfJpegOptimizer.TryOptimize(data, metadataPolicy, preset, cancellationToken,
                    out byte[]? multiPictureCandidate, out OptimizationStatus failureStatus, out string failureDetail) ||
                    multiPictureCandidate is null)
                {
                    return AuxiliaryRetained(Result(failureStatus, length, failureDetail), outputOptions.RemoveAuxiliaryImages);
                }

                byte[]? singleImageCandidate = null;
                bool auxiliaryRemoved = outputOptions.RemoveAuxiliaryImages &&
                    MpfJpegOptimizer.TryRemoveGainMap(data, multiPictureCandidate, metadataPolicy, preset, cancellationToken,
                        out singleImageCandidate);
                if (auxiliaryRemoved)
                {
                    multiPictureCandidate = singleImageCandidate!;
                }

                if (multiPictureCandidate.Length >= data.Length)
                {
                    return AuxiliaryRetained(Result(OptimizationStatus.NotSmaller, length,
                        preset == OptimizationPreset.Lossless ? "NotSmaller" : "NotSmallerLossy"),
                        outputOptions.RemoveAuxiliaryImages);
                }

                cancellationToken.ThrowIfCancellationRequested();
                OptimizationResult published;
                if (outputOptions.SaveAsNewFile)
                {
                    published = PublishNewFile(path, data, multiPictureCandidate, identity, metadataPolicy,
                        outputOptions.FilenameTemplate, cancellationToken, preset);
                }
                else
                {
                    source.Dispose();
                    published = Publish(path, data, multiPictureCandidate, identity, metadataPolicy, cancellationToken, preset);
                }

                if (auxiliaryRemoved && published.Status == OptimizationStatus.Optimized)
                {
                    string primaryDetail = Messages.GetString(preset switch
                    {
                        OptimizationPreset.Lossless => "AuxiliaryPrimaryLossless",
                        OptimizationPreset.HighQuality => "AuxiliaryPrimaryHighQuality",
                        _ => "AuxiliaryPrimarySmallerFiles"
                    })!;
                    return published with
                    {
                        AuxiliaryImageRemoved = true,
                        Detail = primaryDetail + " " + (outputOptions.SaveAsNewFile
                            ? string.Format(Messages.GetString("SavedNewAuxiliaryRemoved")!, Path.GetFileName(published.OutputPath))
                            : Messages.GetString("AuxiliaryRemoved")!)
                    };
                }

                return AuxiliaryRetained(published, outputOptions.RemoveAuxiliaryImages);
            }

            if (webp && IsAnimatedWebP(data))
            {
                if (!AnimatedWebPOptimizer.TryOptimize(data, metadataPolicy, preset, cancellationToken,
                    out byte[]? animatedCandidate, out OptimizationStatus failureStatus, out string failureDetail) ||
                    animatedCandidate is null)
                {
                    return Result(failureStatus, length, failureDetail);
                }

                if (animatedCandidate.Length >= data.Length)
                {
                    return Result(OptimizationStatus.NotSmaller, length,
                        preset == OptimizationPreset.Lossless ? "NotSmaller" : "NotSmallerLossy");
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (outputOptions.SaveAsNewFile)
                {
                    return PublishNewFile(path, data, animatedCandidate, identity, metadataPolicy,
                        outputOptions.FilenameTemplate, cancellationToken, preset);
                }

                source.Dispose();
                return Publish(path, data, animatedCandidate, identity, metadataPolicy, cancellationToken, preset);
            }

            if (png && ApngOptimizer.IsApng(data))
            {
                if (!ApngOptimizer.TryOptimize(data, metadataPolicy, preset, cancellationToken,
                    out byte[]? animatedCandidate, out OptimizationStatus failureStatus, out string failureDetail) ||
                    animatedCandidate is null)
                {
                    return Result(failureStatus, length, failureDetail);
                }

                if (animatedCandidate.Length >= data.Length)
                {
                    return Result(OptimizationStatus.NotSmaller, length,
                        preset == OptimizationPreset.Lossless ? "NotSmaller" : "NotSmallerLossy");
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (outputOptions.SaveAsNewFile)
                {
                    return PublishNewFile(path, data, animatedCandidate, identity, metadataPolicy,
                        outputOptions.FilenameTemplate, cancellationToken, preset);
                }

                source.Dispose();
                return Publish(path, data, animatedCandidate, identity, metadataPolicy, cancellationToken, preset);
            }
            uint width;
            uint height;
            if (webp)
            {
                if (data.Length < 12 || !data.AsSpan(0, 4).SequenceEqual("RIFF"u8) ||
                    !data.AsSpan(8, 4).SequenceEqual("WEBP"u8) ||
                    BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4, 4)) != data.Length - 8)
                {
                    return Result(OptimizationStatus.Failed, length, "Invalid");
                }

                if (!CandidateVerifier.TryGetDimensions(data, imageFormat, out width, out height))
                {
                    return Result(OptimizationStatus.Unverifiable, length, "VerifyStructure");
                }
            }
            else if (!TryDimensions(data, png, out width, out height, out bool animated))
            {
                return Result(OptimizationStatus.Failed, length, "Invalid");
            }
            else if (animated)
            {
                return Result(OptimizationStatus.Unsupported, length, "Animated");
            }

            if (width == 0 || height == 0 || (long)width * height > ImageSizeLimits.MaxPixels)
            {
                return Result(OptimizationStatus.Unsupported, length, "Limit");
            }

            if (!CandidateVerifier.TryGetDimensions(data, imageFormat, out uint checkedWidth, out uint checkedHeight) ||
                checkedWidth != width || checkedHeight != height)
            {
                return Result(OptimizationStatus.Unverifiable, length, "VerifyStructure");
            }

            byte[] encodingInput = data;
            if (metadataPolicy == MetadataPolicy.RemoveNonessential)
            {
                if (webp)
                {
                    return Result(OptimizationStatus.Unverifiable, length, "WebPRemovalUnsupported");
                }

                encodingInput = MetadataRemoval.Remove(data, imageFormat, out int removed);
                if (removed == 0)
                {
                    return Result(OptimizationStatus.Unverifiable, length, "RemovalUnavailable");
                }
            }

            MagickFormat format = webp ? MagickFormat.WebP : png ? MagickFormat.Png : MagickFormat.Jpeg;
            byte[] candidate;
            using (MagickImage image = new(data, format))
            {
                if (image.Width != width || image.Height != height)
                {
                    return Result(OptimizationStatus.Unverifiable, length, "Dimensions");
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (preset != OptimizationPreset.Lossless)
                {
                    uint quality = preset == OptimizationPreset.HighQuality ? 90u : 75u;
                    if (webp)
                    {
                        image.Quality = quality;
                        candidate = image.ToByteArray(new WebPWriteDefines { Lossless = false, Exact = true, AlphaQuality = 100, Method = 6 });
                    }
                    else if (png)
                    {
                        if (!PngCandidate.SupportsLossyEncoding(encodingInput))
                        {
                            if (metadataPolicy != MetadataPolicy.RemoveNonessential)
                            {
                                return Result(OptimizationStatus.Unverifiable, length, "VerifyStructure");
                            }

                            candidate = encodingInput;
                        }
                        else
                        {
                            image.Quantize(new QuantizeSettings { Colors = preset == OptimizationPreset.HighQuality ? 256u : 128u });
                            byte[]? sameStructure = EncodePngWithOriginalColorType(image, encodingInput);
                            byte[]? restored = sameStructure is null ? null : PngCandidate.RestoreOriginalChunks(encodingInput, sameStructure);
                            if (restored is null)
                            {
                                byte[] encoded = image.ToByteArray(new PngWriteDefines { ColorType = ColorType.Palette });
                                restored = PngCandidate.RestoreMetadataForPalette(encodingInput, encoded);
                            }
                            if (restored is null && metadataPolicy != MetadataPolicy.RemoveNonessential)
                            {
                                return Result(OptimizationStatus.Unverifiable, length, "VerifyStructure");
                            }

                            candidate = restored ?? encodingInput;
                        }
                    }
                    else
                    {
                        using MemoryStream output = new();
                        output.Write(encodingInput);
                        output.Position = 0;
                        if (!new ImageMagick.ImageOptimizers.JpegOptimizer().Compress(output, quality))
                        {
                            if (metadataPolicy != MetadataPolicy.RemoveNonessential)
                            {
                                return Result(OptimizationStatus.NotSmaller, length, "NotSmallerLossy");
                            }

                            candidate = encodingInput;
                        }
                        else
                        {
                            candidate = output.ToArray();
                        }
                    }
                }
                else if (webp)
                {
                    image.Quality = 100;
                    candidate = image.ToByteArray(new WebPWriteDefines { Lossless = true, Exact = true, Method = 6 });
                }
                else if (!png)
                {
                    candidate = JpegLosslessOptimizer.Optimize(encodingInput, cancellationToken);
                }
                else
                {
                    using MemoryStream output = new();
                    output.Write(encodingInput);
                    output.Position = 0;
                    ImageMagick.ImageOptimizer optimizer = new();
                    optimizer.LosslessCompress(output);
                    candidate = output.ToArray();
                    if (png)
                    {
                        byte[]? restored = PngCandidate.RestoreOriginalChunks(encodingInput, candidate);
                        if (restored is null)
                        {
                            byte[]? structurePreservingCandidate = EncodePngWithOriginalColorType(image, encodingInput);
                            if (structurePreservingCandidate is not null)
                            {
                                restored = PngCandidate.RestoreOriginalChunks(encodingInput, structurePreservingCandidate);
                            }
                        }

                        if (restored is null)
                        {
                            if (metadataPolicy == MetadataPolicy.Preserve)
                            {
                                return Result(OptimizationStatus.Unverifiable, length, "VerifyStructure");
                            }

                            restored = encodingInput;
                        }

                        candidate = restored;
                    }
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (metadataPolicy == MetadataPolicy.RemoveNonessential && candidate.Length >= encodingInput.Length)
            {
                candidate = encodingInput;
                preset = OptimizationPreset.Lossless;
            }

            if (candidate.Length >= length)
            {
                return Result(OptimizationStatus.NotSmaller, length, preset == OptimizationPreset.Lossless ? "NotSmaller" : "NotSmallerLossy");
            }

            CandidateVerificationResult verification = CandidateVerifier.Verify(data, candidate, imageFormat, metadataPolicy, cancellationToken, preset);
            if (!verification.Accepted && metadataPolicy == MetadataPolicy.RemoveNonessential &&
                !candidate.AsSpan().SequenceEqual(encodingInput))
            {
                candidate = encodingInput;
                preset = OptimizationPreset.Lossless;
                verification = CandidateVerifier.Verify(data, candidate, imageFormat, metadataPolicy, cancellationToken);
            }

            if (!verification.Accepted)
            {
                return new OptimizationResult(OptimizationStatus.Unverifiable, length, length, verification.Detail);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (outputOptions.SaveAsNewFile)
            {
                return PublishNewFile(path, data, candidate, identity, metadataPolicy, outputOptions.FilenameTemplate, cancellationToken, preset);
            }

            source.Dispose();
            return Publish(path, data, candidate, identity, metadataPolicy, cancellationToken, preset);
        }
        catch (OperationCanceledException)
        {
            return Result(OptimizationStatus.Cancelled, length, "Cancelled");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                                   NotSupportedException or MagickException or OverflowException or Win32Exception)
        {
            return new OptimizationResult(OptimizationStatus.Failed, length, length,
                string.Format(Messages.GetString("Error")!, ex.Message));
        }
    }

    private static bool IsCloudPlaceholder(string path, out TransactionalFileCommit.FileIdentity? identity)
    {
        identity = null;
        using SafeFileHandle handle = CreateFileW(path, 0x80, 7, 0, 3, 0x00200000, 0);
        if (handle.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        if (!GetFileInformationByHandleEx(handle, 9, out FileAttributeTagInfo info, (uint)Marshal.SizeOf<FileAttributeTagInfo>()))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        uint state = CfGetPlaceholderStateFromAttributeTag(info.Attributes, info.ReparseTag);
        if (state == uint.MaxValue || (state & 1) == 0)
        {
            return false;
        }

        identity = TransactionalFileCommit.ReadIdentity(handle);
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileAttributeTagInfo
    {
        public uint Attributes;
        public uint ReparseTag;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security, uint creation, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, out FileAttributeTagInfo information, uint size);

    [DllImport("cldapi.dll")]
    private static extern uint CfGetPlaceholderStateFromAttributeTag(uint attributes, uint reparseTag);

    private static OptimizationResult AuxiliaryRetained(OptimizationResult result, bool requested) =>
        requested ? result with { Detail = result.Detail + " " + Messages.GetString("AuxiliaryRetained")! } : result;

    private OptimizationResult PublishNewFile(string path, byte[] original, byte[] candidate,
        TransactionalFileCommit.FileIdentity originalIdentity,
        MetadataPolicy policy, string template, CancellationToken cancellationToken, OptimizationPreset preset)
    {
        string directory = Path.GetDirectoryName(path)!;
        string name = template.Replace("{name}", Path.GetFileNameWithoutExtension(path), StringComparison.Ordinal);
        string extension = Path.GetExtension(path);
        using PrivateCandidateFile temporary = PrivateCandidateFile.Create(directory, candidate);
        RecycleEvidence evidence = new(
            FileFingerprint.Create(originalIdentity, original),
            FileFingerprint.Create(temporary.Identity, candidate));
        for (int number = 1; number < int.MaxValue; number++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string suffix = number == 1 ? "" : $" ({number})";
            string destination = Path.Combine(directory, name + suffix + extension);
            bool published = false;
            publicationObserver?.PublicationStarting(destination);
            try
            {
                published = temporary.TryPublish(destination);
                if (published)
                {
                    string message = preset != OptimizationPreset.Lossless
                        ? policy == MetadataPolicy.RemoveNonessential ? "SavedNewLossyRemoval" : "SavedNewLossy"
                        : policy == MetadataPolicy.RemoveNonessential ? "SavedNewRemoval" : "SavedNew";
                    return new OptimizationResult(OptimizationStatus.Optimized, original.Length, candidate.Length,
                        string.Format(Messages.GetString(message)!, Path.GetFileName(destination)), destination, evidence);
                }
            }
            finally
            {
                publicationObserver?.PublicationFinished(destination, published);
            }
        }

        throw new IOException(Messages.GetString("OutputNamesExhausted")!);
    }

    private static byte[]? EncodePngWithOriginalColorType(MagickImage image, byte[] original)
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
        if (colorType is null)
        {
            return null;
        }

        return image.ToByteArray(new PngWriteDefines
        {
            BitDepth = original[24],
            ColorType = colorType,
            PreserveColorMap = colorType == ColorType.Palette
        });
    }

    private OptimizationResult Publish(string path, byte[] original, byte[] candidate,
        TransactionalFileCommit.FileIdentity identity, MetadataPolicy metadataPolicy, CancellationToken cancellationToken, OptimizationPreset preset)
    {
        long length = original.Length;
        PrivateCandidateFile? temporary = null;
        OptimizationResult result = Result(OptimizationStatus.Failed, length, "Publication");
        try
        {
            string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
            temporary = PrivateCandidateFile.Create(directory, candidate);
            cancellationToken.ThrowIfCancellationRequested();
            bool published = false;
            publicationObserver?.PublicationStarting(path);
            try
            {
                TransactionalFileCommit.Commit(path, SHA256.HashData(original), temporary.Path, cancellationToken, identity);
                published = true;
            }
            finally
            {
                publicationObserver?.PublicationFinished(path, published);
            }
            string message = preset != OptimizationPreset.Lossless
                ? metadataPolicy == MetadataPolicy.RemoveNonessential ? "OptimizedLossyRemoval" : "OptimizedLossy"
                : metadataPolicy == MetadataPolicy.RemoveNonessential ? "OptimizedRemoval" : "Optimized";
            result = new OptimizationResult(OptimizationStatus.Optimized, length, candidate.Length, Messages.GetString(message)!);
        }
        catch (TransactionalFileCommit.InputChangedException)
        {
            result = Result(OptimizationStatus.ChangedExternally, length, "Changed");
        }
        catch (Win32Exception ex)
        {
            result = new OptimizationResult(OptimizationStatus.Unverifiable, length, length,
                string.Format(Messages.GetString("TransactionUnavailable")!, ex.Message));
        }
        catch (OperationCanceledException)
        {
            result = Result(OptimizationStatus.Cancelled, length, "Cancelled");
        }
        catch (Exception ex)
        {
            result = new OptimizationResult(OptimizationStatus.Failed, length, length,
                string.Format(Messages.GetString("Error")!, ex.Message));
        }
        finally
        {
            try
            {
                temporary?.Dispose();
            }
            catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException)
            {
                result = result with { Detail = result.Detail + " " + string.Format(Messages.GetString("Cleanup")!, ex.Message) };
            }
        }

        return result;
    }

    private static bool IsAnimatedWebP(ReadOnlySpan<byte> data)
    {
        int offset = 12;
        while (offset <= data.Length - 8)
        {
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 4, 4));
            if (size > data.Length - offset - 8 || size + (size & 1) > data.Length - offset - 8)
            {
                break;
            }

            ReadOnlySpan<byte> type = data.Slice(offset, 4);
            if (type.SequenceEqual("ANIM"u8) || type.SequenceEqual("ANMF"u8) ||
                (type.SequenceEqual("VP8X"u8) && size >= 1 && (data[offset + 8] & 2) != 0))
            {
                return true;
            }

            offset += checked(8 + (int)size + (int)(size & 1));
        }

        return false;
    }

    private static OptimizationResult Result(OptimizationStatus status, long length, string message)
    {
        return new OptimizationResult(status, length, length, Messages.GetString(message)!);
    }

    private static bool TryDimensions(ReadOnlySpan<byte> data, bool png, out uint width, out uint height, out bool animated)
    {
        width = 0;
        height = 0;
        animated = false;
        if (png)
        {
            if (data.Length < 33 || !data[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
                BinaryPrimitives.ReadUInt32BigEndian(data.Slice(8, 4)) != 13 ||
                !data.Slice(12, 4).SequenceEqual("IHDR"u8))
            {
                return false;
            }

            width = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(16, 4));
            height = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(20, 4));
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
                    animated = true;
                }

                offset += checked((int)size + 12);
                if (type.SequenceEqual("IEND"u8))
                {
                    return offset == data.Length;
                }
            }

            return false;
        }

        if (data.Length < 4 || data[0] != 0xff || data[1] != 0xd8)
        {
            return false;
        }

        int position = 2;
        while (position < data.Length)
        {
            if (data[position++] != 0xff)
            {
                return false;
            }

            while (position < data.Length && data[position] == 0xff)
            {
                position++;
            }

            if (position >= data.Length)
            {
                return false;
            }

            byte marker = data[position++];
            if (marker == 0xda)
            {
                return width != 0 && height != 0;
            }

            if (marker == 0xd9 || marker == 0 || position + 2 > data.Length)
            {
                return false;
            }

            int size = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(position, 2));
            if (size < 2 || size > data.Length - position)
            {
                return false;
            }

            if (marker == 0xe2 && size >= 6 && data.Slice(position + 2, 4).SequenceEqual("MPF\0"u8))
            {
                animated = true;
            }

            if (marker is 0xc0 or 0xc1 or 0xc2 or 0xc3 or 0xc5 or 0xc6 or 0xc7 or 0xc9 or 0xca or 0xcb or 0xcd or 0xce or 0xcf)
            {
                if (size < 8)
                {
                    return false;
                }

                height = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(position + 3, 2));
                width = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(position + 5, 2));
            }

            position += size;
        }

        return false;
    }
}
