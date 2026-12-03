using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using ImageMagick;
using ImageMagick.Formats;
using ImageOptimizer.Core;
using Microsoft.Win32.SafeHandles;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ImageOptimizer.Core.Tests;

[TestClass]
public sealed class ImageOptimizationServiceTests
{
    private string directory = null!;
    private readonly ImageOptimizationService service = new();

    [TestInitialize]
    public void Initialize()
    {
        directory = Path.Combine(Directory.GetCurrentDirectory(), "core-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
    }

    [TestCleanup]
    public void Cleanup()
    {
        Directory.Delete(directory, true);
    }

    [TestMethod]
    public async Task JpegAbovePreviousPixelLimitCanProduceVerifiedCandidate()
    {
        string path = Path.Combine(directory, "large.jpg");
        using (MagickImage image = new(MagickColors.Red, 4001, 4000))
        {
            image.SetAttribute("comment", "removable metadata");
            image.Write(path, MagickFormat.Jpeg);
        }

        byte[] before = File.ReadAllBytes(path);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.RemoveNonessential, CancellationToken.None,
            new OutputOptions(true, "{name}-optimized"));

        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
        byte[] candidate = File.ReadAllBytes(result.OutputPath!);
        Assert.IsTrue(candidate.Length < before.Length);
        Assert.IsTrue(CandidateVerifier.Verify(before, candidate, ImageFormat.Jpeg, MetadataPolicy.RemoveNonessential).Accepted);
    }

    [TestMethod]
    public async Task InputAboveByteLimitIsRejectedWithoutModification()
    {
        string path = Path.Combine(directory, "oversized.jpg");
        using (FileStream file = File.Create(path))
        {
            file.SetLength(32L * 1024 * 1024 + 1);
        }

        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None);

        Assert.AreEqual(OptimizationStatus.Unsupported, result.Status);
        Assert.AreEqual("The file exceeds the input size or image dimension limit.", result.Detail);
        Assert.AreEqual(32L * 1024 * 1024 + 1, new FileInfo(path).Length);
    }

    [TestMethod]
    public async Task ImageAbovePixelLimitIsRejectedBeforeDecode()
    {
        string path = Path.Combine(directory, "oversized.png");
        using MemoryStream png = new();
        png.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        byte[] header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, 8001);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), 5000);
        header[8] = 8;
        header[9] = 2;
        WriteChunk(png, "IHDR", header);
        WriteChunk(png, "IDAT", []);
        WriteChunk(png, "IEND", []);
        byte[] before = png.ToArray();
        File.WriteAllBytes(path, before);

        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None);

        Assert.AreEqual(OptimizationStatus.Unsupported, result.Status);
        Assert.AreEqual("The file exceeds the input size or image dimension limit.", result.Detail);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
    }

    [TestMethod]
    [DataRow("png", MagickFormat.Png, OptimizationPreset.HighQuality)]
    [DataRow("png", MagickFormat.Png, OptimizationPreset.SmallerFiles)]
    [DataRow("jpg", MagickFormat.Jpeg, OptimizationPreset.HighQuality)]
    [DataRow("jpg", MagickFormat.Jpeg, OptimizationPreset.SmallerFiles)]
    [DataRow("webp", MagickFormat.WebP, OptimizationPreset.HighQuality)]
    [DataRow("webp", MagickFormat.WebP, OptimizationPreset.SmallerFiles)]
    public async Task LossyPresetsProduceSmallerVerifiedImages(string extension, MagickFormat format, OptimizationPreset preset)
    {
        string path = Path.Combine(directory, "gradient." + extension);
        using (MagickImage image = new(MagickColors.Black, 128, 128))
        {
            image.Depth = 8;
            image.Quality = 100;
            using (IPixelCollection<ushort> pixels = image.GetPixels())
            {
                uint random = 1729;
                for (int y = 0; y < 128; y++)
                {
                    for (int x = 0; x < 128; x++)
                    {
                        random = unchecked(random * 1664525 + 1013904223);
                        pixels.SetPixel(x, y, [(ushort)((random >> 24) * 257), (ushort)(((random >> 16) & 255) * 257), (ushort)(((random >> 8) & 255) * 257)]);
                    }
                }
            }

            byte[] data = format switch
            {
                MagickFormat.Png => image.ToByteArray(new PngWriteDefines { CompressionLevel = 0 }),
                MagickFormat.WebP => image.ToByteArray(new WebPWriteDefines { Lossless = true, Exact = true }),
                _ => image.ToByteArray(new JpegWriteDefines { OptimizeCoding = false })
            };
            File.WriteAllBytes(path, data);
        }

        byte[] before = File.ReadAllBytes(path);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None,
            new OutputOptions(true, "{name}-optimized"), preset);
        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
        byte[] after = File.ReadAllBytes(result.OutputPath!);
        Assert.IsTrue(after.Length < before.Length);
        ImageFormat imageFormat = format == MagickFormat.Png ? ImageFormat.Png : format == MagickFormat.WebP ? ImageFormat.WebP : ImageFormat.Jpeg;
        Assert.IsTrue(CandidateVerifier.Verify(before, after, imageFormat, MetadataPolicy.Preserve, CancellationToken.None, preset).Accepted);
        Assert.IsFalse(CandidateVerifier.Verify(before, after, imageFormat, MetadataPolicy.Preserve).Accepted);
        uint quality = preset == OptimizationPreset.HighQuality ? 90u : 75u;
        if (format == MagickFormat.Png)
        {
            using MagickImage output = new(after, format);
            using IPixelCollection<ushort> pixels = output.GetPixels();
            ushort[] samples = pixels.ToShortArray(0, 0, output.Width, output.Height, PixelMapping.RGBA)!;
            HashSet<(ushort, ushort, ushort)> colors = [];
            for (int i = 0; i < samples.Length; i += 4)
            {
                colors.Add((samples[i], samples[i + 1], samples[i + 2]));
            }
            Assert.IsTrue(colors.Count <= (preset == OptimizationPreset.HighQuality ? 256 : 128), $"Found {colors.Count} colors.");
        }
        else if (format == MagickFormat.WebP)
        {
            using MagickImage input = new(before, format);
            input.Quality = quality;
            byte[] expected = input.ToByteArray(new WebPWriteDefines { Lossless = false, Exact = true, AlphaQuality = 100, Method = 6 });
            CollectionAssert.AreEqual(expected, after);
        }
        else
        {
            using MemoryStream expected = new();
            expected.Write(before);
            expected.Position = 0;
            Assert.IsTrue(new ImageMagick.ImageOptimizers.JpegOptimizer().Compress(expected, quality));
            CollectionAssert.AreEqual(expected.ToArray(), after);
        }
    }

    [TestMethod]
    [DataRow("png", MagickFormat.Png)]
    [DataRow("jpg", MagickFormat.Jpeg)]
    public async Task LossyPresetCanRemoveOnlyAllowedMetadata(string extension, MagickFormat format)
    {
        string path = Path.Combine(directory, "comment." + extension);
        using (MagickImage image = new(MagickColors.Red, 128, 128))
        {
            image.Depth = 8;
            image.Quality = 100;
            image.SetAttribute("comment", "remove this comment");
            byte[] data = format == MagickFormat.Png
                ? image.ToByteArray(new PngWriteDefines { CompressionLevel = 0 })
                : image.ToByteArray(new JpegWriteDefines { OptimizeCoding = false });
            File.WriteAllBytes(path, data);
        }

        byte[] before = File.ReadAllBytes(path);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.RemoveNonessential, CancellationToken.None,
            new OutputOptions(true, "{name}-optimized"), OptimizationPreset.SmallerFiles);
        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        byte[] after = File.ReadAllBytes(result.OutputPath!);
        ImageFormat imageFormat = format == MagickFormat.Png ? ImageFormat.Png : ImageFormat.Jpeg;
        Assert.IsTrue(CandidateVerifier.Verify(before, after, imageFormat, MetadataPolicy.RemoveNonessential,
            CancellationToken.None, OptimizationPreset.SmallerFiles).Accepted);
    }

    [TestMethod]
    public async Task LossyPngPreservesTransparencySamples()
    {
        string path = Path.Combine(directory, "transparent.png");
        using MemoryStream png = new();
        png.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        byte[] header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, 64);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), 64);
        header[8] = 8;
        header[9] = 6;
        WriteChunk(png, "IHDR", header);
        using MemoryStream compressed = new();
        using (ZLibStream compressor = new(compressed, CompressionLevel.NoCompression, leaveOpen: true))
        {
            for (int y = 0; y < 64; y++)
            {
                compressor.WriteByte(0);
                for (int x = 0; x < 64; x++)
                {
                    compressor.Write([(byte)(x * 4), (byte)(y * 4), 100, (byte)(x < 32 ? 0 : 255)]);
                }
            }
        }

        WriteChunk(png, "IDAT", compressed.ToArray());
        WriteChunk(png, "IEND", []);
        byte[] before = png.ToArray();
        File.WriteAllBytes(path, before);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None,
            new OutputOptions(true, "{name}-optimized"), OptimizationPreset.SmallerFiles);
        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        byte[] after = File.ReadAllBytes(result.OutputPath!);
        Assert.IsTrue(CandidateVerifier.Verify(before, after, ImageFormat.Png, MetadataPolicy.Preserve,
            CancellationToken.None, OptimizationPreset.SmallerFiles).Accepted);
    }

    [TestMethod]
    [DataRow("png", MagickFormat.Png)]
    [DataRow("jpg", MagickFormat.Jpeg)]
    public async Task ValidImagesPreservePixelsAndMetadata(string extension, MagickFormat format)
    {
        string path = Path.Combine(directory, "image." + extension);
        using (MagickImage image = new(MagickColors.Red, 120, 120))
        {
            image.SetAttribute("comment", "metadata that must be preserved");
            image.Write(path, format);
        }

        byte[] before = File.ReadAllBytes(path);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None);
        Assert.IsTrue(result.Status is OptimizationStatus.Unverifiable or OptimizationStatus.NotSmaller or OptimizationStatus.Optimized, result.Detail);
        Assert.AreEqual(before.Length, result.OriginalBytes);
        byte[] after = File.ReadAllBytes(path);
        Assert.AreEqual(after.Length, result.ResultBytes);
        if (result.Status == OptimizationStatus.Optimized)
        {
            Assert.IsTrue(CandidateVerifier.Verify(before, after, format == MagickFormat.Png ? ImageFormat.Png : ImageFormat.Jpeg, MetadataPolicy.Preserve).Accepted);
        }
        else
        {
            CollectionAssert.AreEqual(before, after);
        }
        Assert.HasCount(1, Directory.GetFiles(directory));
    }

    [TestMethod]
    public async Task OpaqueAlphaPngIsOptimizedWithoutChangingPixelsOrChannelLayout()
    {
        string path = Path.Combine(directory, "opaque-alpha.png");
        const int width = 7;
        int height = width;
        using MemoryStream png = new();
        png.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        byte[] header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)height);
        header[8] = 8;
        header[9] = 6;
        WriteChunk(png, "IHDR", header);
        byte[] raw = new byte[height * (1 + width * 4)];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int offset = y * (1 + width * 4) + 1 + x * 4;
                raw[offset] = 255;
                raw[offset + 1] = 0;
                raw[offset + 2] = 0;
                raw[offset + 3] = 255;
            }
        }

        using MemoryStream compressed = new();
        using (ZLibStream compressor = new(compressed, CompressionLevel.NoCompression, leaveOpen: true))
        {
            compressor.Write(raw);
        }

        WriteChunk(png, "IDAT", compressed.ToArray());
        WriteChunk(png, "IEND", []);
        byte[] original = png.ToArray();
        File.WriteAllBytes(path, original);

        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None);
        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        Assert.IsTrue(result.ResultBytes < result.OriginalBytes);
        byte[] optimized = File.ReadAllBytes(path);
        Assert.IsTrue(CandidateVerifier.Verify(original, optimized, ImageFormat.Png, MetadataPolicy.Preserve).Accepted);
        Assert.AreEqual((byte)6, optimized[25]);
    }

    [TestMethod]
    [DataRow(OptimizationPreset.Lossless)]
    [DataRow(OptimizationPreset.SmallerFiles)]
    public async Task SmallerVerifiedPngIsCommittedAtomically(OptimizationPreset preset)
    {
        string path = Path.Combine(directory, "uncompressed.png");
        using MemoryStream png = new();
        png.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        byte[] header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, 64);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), 64);
        header[8] = 8;
        header[9] = 2;
        WriteChunk(png, "IHDR", header);
        using MemoryStream compressed = new();
        using (ZLibStream compressor = new(compressed, CompressionLevel.NoCompression, leaveOpen: true))
        {
            byte[] raw = new byte[64 * (1 + 64 * 3)];
            for (int y = 0; y < 64; y++)
            {
                for (int x = 0; x < 64; x++)
                {
                    int offset = y * (1 + 64 * 3) + 1 + x * 3;
                    raw[offset] = (byte)(x * 4);
                    raw[offset + 1] = (byte)(y * 4);
                    raw[offset + 2] = (byte)((x * 3 + y * 5) & 255);
                }
            }

            compressor.Write(raw);
        }

        WriteChunk(png, "IDAT", compressed.ToArray());
        WriteChunk(png, "IEND", []);
        byte[] before = png.ToArray();
        File.WriteAllBytes(path, before);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None, preset: preset);
        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        Assert.IsTrue(result.ResultBytes < result.OriginalBytes);
        byte[] after = File.ReadAllBytes(path);
        Assert.IsTrue(CandidateVerifier.Verify(before, after, ImageFormat.Png, MetadataPolicy.Preserve, CancellationToken.None, preset).Accepted);
        Assert.HasCount(1, Directory.GetFiles(directory));
    }

    [TestMethod]
    public async Task ReoptimizedCandidateIsReportedNotSmaller()
    {
        string path = Path.Combine(directory, "compact.png");
        using MagickImage image = new(MagickColors.Red, 1, 1);
        using MemoryStream stream = new();
        image.Write(stream, MagickFormat.Png);
        stream.Position = 0;
        new ImageMagick.ImageOptimizer().LosslessCompress(stream);
        File.WriteAllBytes(path, stream.ToArray());
        byte[] before = File.ReadAllBytes(path);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None);
        Assert.AreEqual(OptimizationStatus.NotSmaller, result.Status, result.Detail);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
    }

    [TestMethod]
    public async Task SmallerVerifiedJpegIsCommittedAtomically()
    {
        string path = Path.Combine(directory, "unoptimized.jpg");
        using MagickImage image = new(MagickColors.Red, 128, 128);
        image.Quality = 80;
        byte[] before = image.ToByteArray(new JpegWriteDefines { OptimizeCoding = false });
        File.WriteAllBytes(path, before);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None);
        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        byte[] after = File.ReadAllBytes(path);
        Assert.IsTrue(after.Length < before.Length);
        Assert.IsTrue(CandidateVerifier.Verify(before, after, ImageFormat.Jpeg, MetadataPolicy.Preserve).Accepted);
        Assert.HasCount(1, Directory.GetFiles(directory));
    }

    [TestMethod]
    public async Task SaveAsNewKeepsOriginalAndNumbersExistingOutputs()
    {
        string path = Path.Combine(directory, "unoptimized.jpg");
        using MagickImage image = new(MagickColors.Red, 128, 128);
        image.Quality = 80;
        byte[] before = image.ToByteArray(new JpegWriteDefines { OptimizeCoding = false });
        File.WriteAllBytes(path, before);
        string existing = Path.Combine(directory, "unoptimized-optimized.jpg");
        File.WriteAllBytes(existing, [9, 8, 7]);

        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None,
            new OutputOptions(true, OutputOptions.DefaultTemplate));

        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        Assert.AreEqual(Path.Combine(directory, "unoptimized-optimized (2).jpg"), result.OutputPath);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
        CollectionAssert.AreEqual(new byte[] { 9, 8, 7 }, File.ReadAllBytes(existing));
        byte[] after = File.ReadAllBytes(result.OutputPath!);
        Assert.IsTrue(after.Length < before.Length);
        Assert.IsTrue(CandidateVerifier.Verify(before, after, ImageFormat.Jpeg, MetadataPolicy.Preserve).Accepted);
        Assert.HasCount(3, Directory.GetFiles(directory));
    }

    [TestMethod]
    public async Task SaveAsNewRejectsInvalidTemplateWithoutWriting()
    {
        string path = Path.Combine(directory, "input.jpg");
        File.WriteAllBytes(path, [1, 2, 3]);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None,
            new OutputOptions(true, "..\\{name}"));
        Assert.AreEqual(OptimizationStatus.Failed, result.Status);
        Assert.HasCount(1, Directory.GetFiles(directory));
    }

    [TestMethod]
    public async Task SaveAsNewNeverReplacesOriginalWhenTemplateHasNoSuffix()
    {
        string path = Path.Combine(directory, "input.jpg");
        using MagickImage image = new(MagickColors.Red, 128, 128);
        image.Quality = 80;
        byte[] before = image.ToByteArray(new JpegWriteDefines { OptimizeCoding = false });
        File.WriteAllBytes(path, before);

        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None,
            new OutputOptions(true, "{name}"));

        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        Assert.AreEqual(Path.Combine(directory, "input (2).jpg"), result.OutputPath);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task RecyclingRejectsChangedOriginalOrOutput(bool changeOriginal)
    {
        string path = Path.Combine(directory, "recycle-source.jpg");
        using MagickImage image = new(MagickColors.Red, 128, 128);
        image.Quality = 80;
        File.WriteAllBytes(path, image.ToByteArray(new JpegWriteDefines { OptimizeCoding = false }));
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None,
            new OutputOptions(true, OutputOptions.DefaultTemplate));
        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        Assert.IsNotNull(result.OutputPath);
        Assert.IsNotNull(result.RecycleEvidence);

        File.WriteAllBytes(changeOriginal ? path : result.OutputPath, [1, 2, 3]);
        bool called = false;
        OriginalRecycler recycler = new(_ => called = true);
        await Assert.ThrowsExactlyAsync<IOException>(() => recycler.RecycleAsync(path, result.OutputPath, result.RecycleEvidence));
        Assert.IsFalse(called);
        Assert.IsTrue(File.Exists(path));
        Assert.IsTrue(File.Exists(result.OutputPath));
    }

    [TestMethod]
    public async Task RecyclingProtectsVerifiedOutputDuringShellOperation()
    {
        string path = Path.Combine(directory, "recycle-source.jpg");
        using MagickImage image = new(MagickColors.Red, 128, 128);
        image.Quality = 80;
        File.WriteAllBytes(path, image.ToByteArray(new JpegWriteDefines { OptimizeCoding = false }));
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None,
            new OutputOptions(true, OutputOptions.DefaultTemplate));
        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        Assert.IsNotNull(result.OutputPath);
        Assert.IsNotNull(result.RecycleEvidence);

        bool called = false;
        OriginalRecycler recycler = new(original =>
        {
            Assert.AreEqual(path, original);
            Assert.ThrowsExactly<IOException>(() => File.WriteAllBytes(result.OutputPath, [1]));
            called = true;
        });
        await recycler.RecycleAsync(path, result.OutputPath, result.RecycleEvidence);
        Assert.IsTrue(called);
        Assert.IsTrue(File.Exists(path));
    }

    [TestMethod]
    public async Task RecyclingRejectsByteIdenticalReplacement()
    {
        string path = Path.Combine(directory, "recycle-source.jpg");
        using MagickImage image = new(MagickColors.Red, 128, 128);
        image.Quality = 80;
        byte[] before = image.ToByteArray(new JpegWriteDefines { OptimizeCoding = false });
        File.WriteAllBytes(path, before);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None,
            new OutputOptions(true, OutputOptions.DefaultTemplate));
        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        Assert.IsNotNull(result.OutputPath);
        Assert.IsNotNull(result.RecycleEvidence);

        File.Move(path, path + ".old");
        File.WriteAllBytes(path, before);
        bool called = false;
        OriginalRecycler recycler = new(_ => called = true);
        await Assert.ThrowsExactlyAsync<IOException>(() => recycler.RecycleAsync(path, result.OutputPath, result.RecycleEvidence));
        Assert.IsFalse(called);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
    }

    [TestMethod]
    public async Task SaveAsNewSupportsReadOnlyOriginal()
    {
        string path = Path.Combine(directory, "readonly.jpg");
        using MagickImage image = new(MagickColors.Red, 128, 128);
        image.Quality = 80;
        byte[] before = image.ToByteArray(new JpegWriteDefines { OptimizeCoding = false });
        File.WriteAllBytes(path, before);
        File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
        try
        {
            OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None,
                new OutputOptions(true, OutputOptions.DefaultTemplate));
            Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
            Assert.IsTrue(File.Exists(result.OutputPath));
        }

        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
    }

    [TestMethod]
    public async Task UnavailableTransactionSuggestsNewFileWithoutChangingOriginal()
    {
        string path = Path.Combine(directory, "locked-commit.jpg");
        using MagickImage image = new(MagickColors.Red, 128, 128);
        image.Quality = 80;
        byte[] before = image.ToByteArray(new JpegWriteDefines { OptimizeCoding = false });
        File.WriteAllBytes(path, before);
        FileStream? guard = null;
        ImageOptimizationService blocked = new(() =>
            guard = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read));
        try
        {
            OptimizationResult result = await blocked.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None);
            Assert.AreEqual(OptimizationStatus.Unverifiable, result.Status, result.Detail);
            StringAssert.Contains(result.Detail, "OneDrive");
            StringAssert.Contains(result.Detail, "Save optimized images as new files");
            StringAssert.Contains(result.Detail, "original was not changed");
            CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
        }
        finally
        {
            guard?.Dispose();
        }
    }

    [TestMethod]
    public async Task TransparentWebPIsVerifiedBeforePublication()
    {
        string path = Path.Combine(directory, "transparent.webp");
        using (MagickImage image = new(MagickColors.Transparent, 4, 4))
        {
            image.Write(path, MagickFormat.WebP);
        }

        byte[] before = File.ReadAllBytes(path);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.RemoveNonessential, CancellationToken.None);
        Assert.IsTrue(result.Status is OptimizationStatus.Unverifiable or OptimizationStatus.NotSmaller or OptimizationStatus.Optimized, result.Detail);
        byte[] after = File.ReadAllBytes(path);
        if (result.Status == OptimizationStatus.Optimized)
        {
            Assert.IsTrue(CandidateVerifier.Verify(before, after, ImageFormat.WebP, MetadataPolicy.RemoveNonessential).Accepted);
        }
        else
        {
            CollectionAssert.AreEqual(before, after);
        }
    }

    [TestMethod]
    public async Task AnimatedPngIsSkipped()
    {
        string path = Path.Combine(directory, "animated.png");
        byte[] png;
        using (MagickImage image = new(MagickColors.Red, 4, 4))
        {
            png = image.ToByteArray(MagickFormat.Png);
        }

        using MemoryStream output = new();
        output.Write(png.AsSpan(0, 33));
        WriteChunk(output, "acTL", [0, 0, 0, 2, 0, 0, 0, 0]);
        byte[] frame = new byte[26];
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(4), 4);
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(8), 4);
        frame[21] = 1;
        frame[23] = 10;
        WriteChunk(output, "fcTL", frame);
        int position = 33;
        byte[]? compressed = null;
        while (position < png.Length)
        {
            int size = (int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(position));
            string type = Encoding.ASCII.GetString(png, position + 4, 4);
            if (type == "IDAT")
            {
                compressed = png.AsSpan(position + 8, size).ToArray();
            }

            if (type == "IEND")
            {
                break;
            }

            output.Write(png.AsSpan(position, size + 12));
            position += size + 12;
        }

        Assert.IsNotNull(compressed);
        BinaryPrimitives.WriteUInt32BigEndian(frame, 1);
        WriteChunk(output, "fcTL", frame);
        byte[] secondFrame = new byte[compressed.Length + 4];
        BinaryPrimitives.WriteUInt32BigEndian(secondFrame, 2);
        compressed.CopyTo(secondFrame, 4);
        WriteChunk(output, "fdAT", secondFrame);
        WriteChunk(output, "IEND", []);
        File.WriteAllBytes(path, output.ToArray());
        byte[] before = File.ReadAllBytes(path);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None);
        Assert.AreEqual(OptimizationStatus.Unsupported, result.Status, result.Detail);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
    }

    [TestMethod]
    public async Task AnimatedWebPIsSkipped()
    {
        string path = Path.Combine(directory, "animated.webp");
        byte[] file =
        [
            0x52, 0x49, 0x46, 0x46, 0x1c, 0, 0, 0, 0x57, 0x45, 0x42, 0x50,
            0x56, 0x50, 0x38, 0x58, 10, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            0x41, 0x4e, 0x49, 0x4d, 6, 0, 0, 0, 0, 0, 0, 0, 0, 0
        ];
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), (uint)file.Length - 8);
        File.WriteAllBytes(path, file);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None);
        Assert.AreEqual(OptimizationStatus.Unsupported, result.Status, result.Detail);
        CollectionAssert.AreEqual(file, File.ReadAllBytes(path));
    }

    private static void WriteChunk(Stream stream, string name, byte[] payload)
    {
        byte[] type = Encoding.ASCII.GetBytes(name);
        byte[] length = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)payload.Length);
        stream.Write(length);
        stream.Write(type);
        stream.Write(payload);
        uint crc = 0xffffffff;
        foreach (byte value in type.Concat(payload))
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xedb88320u : 0u);
            }
        }

        BinaryPrimitives.WriteUInt32BigEndian(length, ~crc);
        stream.Write(length);
    }

    [TestMethod]
    public async Task InvalidInputAndMismatchedExtensionFailWithoutModification()
    {
        string path = Path.Combine(directory, "bad.png");
        byte[] original = [0xff, 0xd8, 0xff, 0xd9];
        File.WriteAllBytes(path, original);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None);
        Assert.AreEqual(OptimizationStatus.Failed, result.Status);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
    }

    [TestMethod]
    public async Task AlreadyLockedInputIsNotModified()
    {
        string path = Path.Combine(directory, "locked.png");
        File.WriteAllBytes(path, [1, 2, 3]);
        using FileStream locked = new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None);
        Assert.AreEqual(OptimizationStatus.Failed, result.Status);
        Assert.AreEqual(3L, locked.Length);
    }

    [TestMethod]
    public async Task ExternalWriteAndRenameAreBlockedWhileSnapshotIsInUse()
    {
        string path = Path.Combine(directory, "locked-snapshot.png");
        using (MagickImage image = new(MagickColors.Red, 8, 8))
        {
            image.Write(path, MagickFormat.Png);
        }

        byte[] before = File.ReadAllBytes(path);
        using ManualResetEventSlim captured = new();
        using ManualResetEventSlim resume = new();
        ImageOptimizationService paused = new(() =>
        {
            captured.Set();
            if (!resume.Wait(TimeSpan.FromSeconds(10)))
            {
                throw new IOException("Timed out waiting for the test.");
            }
        });
        Task<OptimizationResult> operation = paused.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None);
        try
        {
            Assert.IsTrue(captured.Wait(TimeSpan.FromSeconds(10)));
            Assert.ThrowsExactly<IOException>(() => File.WriteAllBytes(path, [5]));
            Assert.ThrowsExactly<IOException>(() => File.Move(path, path + ".moved"));
        }
        finally
        {
            resume.Set();
            await operation;
        }

        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
    }

    [TestMethod]
    public async Task FileWithAnotherHardLinkIsRejected()
    {
        string path = Path.Combine(directory, "original.png");
        string link = Path.Combine(directory, "link.png");
        File.WriteAllBytes(path, [1, 2, 3]);
        Assert.IsTrue(CreateHardLink(link, path, IntPtr.Zero));
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None);
        Assert.AreEqual(OptimizationStatus.Unsupported, result.Status);
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, File.ReadAllBytes(link));
    }

    [TestMethod]
    public void CandidateHandleDeniesExternalWritesAndDeletesAndCleansUp()
    {
        string path;
        using (PrivateCandidateFile candidate = PrivateCandidateFile.Create(directory, [1, 2, 3]))
        {
            path = candidate.Path;
            Assert.IsTrue(File.Exists(path));
            Assert.ThrowsExactly<IOException>(() => File.WriteAllBytes(path, [9]));
            Assert.ThrowsExactly<IOException>(() => File.Delete(path));
            using FileStream reader = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Assert.AreEqual(1, reader.ReadByte());
        }

        Assert.IsFalse(File.Exists(path));
    }

    [TestMethod]
    public async Task CancelledInputIsNotModified()
    {
        string path = Path.Combine(directory, "cancel.png");
        byte[] original = [1, 2, 3];
        File.WriteAllBytes(path, original);
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, cancellation.Token);
        Assert.AreEqual(OptimizationStatus.Cancelled, result.Status);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
    }

    [TestMethod]
    public void PosixReplacementCannotBypassOriginalNoDeleteSharing()
    {
        string target = Path.Combine(directory, "target");
        string replacement = Path.Combine(directory, "replacement");
        File.WriteAllText(target, "original");
        File.WriteAllText(replacement, "candidate");
        using FileStream original = new(target, FileMode.Open, FileAccess.Read, FileShare.Read);
        using SafeFileHandle candidate = CreateFile(replacement, 0x10000, 0, IntPtr.Zero, 3, 0, IntPtr.Zero);
        Assert.IsFalse(candidate.IsInvalid);
        byte[] name = Encoding.Unicode.GetBytes(target);
        int header = IntPtr.Size == 8 ? 20 : 12;
        byte[] info = new byte[header + name.Length];
        BitConverter.GetBytes(3).CopyTo(info, 0);
        BitConverter.GetBytes(name.Length).CopyTo(info, IntPtr.Size == 8 ? 16 : 8);
        name.CopyTo(info, header);
        bool renamed = SetFileInformationByHandle(candidate, 22, info, (uint)info.Length);
        int error = Marshal.GetLastWin32Error();
        Assert.IsFalse(renamed, "The original lock must not be bypassed.");
        Assert.AreEqual(32, error, $"Unexpected error: {error}");
        Assert.AreEqual("original", File.ReadAllText(target));
    }

    [TestMethod]
    public void DeleteSharingAllowsTargetToChangeDespiteSnapshotHandle()
    {
        string target = Path.Combine(directory, "target");
        string replacement = Path.Combine(directory, "replacement");
        File.WriteAllText(target, "original");
        File.WriteAllText(replacement, "external");
        using FileStream original = new(target, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using SafeFileHandle candidate = CreateFile(replacement, 0x10000, 0, IntPtr.Zero, 3, 0, IntPtr.Zero);
        Assert.IsFalse(candidate.IsInvalid);
        byte[] name = Encoding.Unicode.GetBytes(target);
        int header = IntPtr.Size == 8 ? 20 : 12;
        byte[] info = new byte[header + name.Length];
        BitConverter.GetBytes(3).CopyTo(info, 0);
        BitConverter.GetBytes(name.Length).CopyTo(info, IntPtr.Size == 8 ? 16 : 8);
        name.CopyTo(info, header);
        Assert.IsTrue(SetFileInformationByHandle(candidate, 22, info, (uint)info.Length),
            $"POSIX replacement failed: {Marshal.GetLastWin32Error()}");
        candidate.Dispose();
        Assert.AreEqual("external", File.ReadAllText(target));
        using StreamReader reader = new(original, leaveOpen: true);
        Assert.AreEqual("original", reader.ReadToEnd());
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, byte[] info, uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateHardLinkW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string link, string target, IntPtr security);
}
