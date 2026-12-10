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
        RecordingPublicationObserver observer = new();
        ImageOptimizationService observedService = new(observer);
        string path = Path.Combine(directory, "unoptimized.jpg");
        using MagickImage image = new(MagickColors.Red, 128, 128);
        image.Quality = 80;
        byte[] before = image.ToByteArray(new JpegWriteDefines { OptimizeCoding = false });
        File.WriteAllBytes(path, before);
        OptimizationResult result = await observedService.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None);
        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        byte[] after = File.ReadAllBytes(path);
        Assert.IsTrue(after.Length < before.Length);
        Assert.IsTrue(CandidateVerifier.Verify(before, after, ImageFormat.Jpeg, MetadataPolicy.Preserve).Accepted);
        Assert.HasCount(1, Directory.GetFiles(directory));
        CollectionAssert.AreEqual(new[] { path }, observer.Started.ToArray());
        CollectionAssert.AreEqual(new[] { (path, true) }, observer.Finished.ToArray());
    }

    [TestMethod]
    public async Task SaveAsNewKeepsOriginalAndNumbersExistingOutputs()
    {
        RecordingPublicationObserver observer = new();
        ImageOptimizationService observedService = new(observer);
        string path = Path.Combine(directory, "unoptimized.jpg");
        using MagickImage image = new(MagickColors.Red, 128, 128);
        image.Quality = 80;
        byte[] before = image.ToByteArray(new JpegWriteDefines { OptimizeCoding = false });
        File.WriteAllBytes(path, before);
        string existing = Path.Combine(directory, "unoptimized-optimized.jpg");
        File.WriteAllBytes(existing, [9, 8, 7]);

        OptimizationResult result = await observedService.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None,
            new OutputOptions(true, OutputOptions.DefaultTemplate));

        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        Assert.AreEqual(Path.Combine(directory, "unoptimized-optimized (2).jpg"), result.OutputPath);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
        CollectionAssert.AreEqual(new byte[] { 9, 8, 7 }, File.ReadAllBytes(existing));
        byte[] after = File.ReadAllBytes(result.OutputPath!);
        Assert.IsTrue(after.Length < before.Length);
        Assert.IsTrue(CandidateVerifier.Verify(before, after, ImageFormat.Jpeg, MetadataPolicy.Preserve).Accepted);
        Assert.HasCount(3, Directory.GetFiles(directory));
        CollectionAssert.AreEqual(new[] { existing, result.OutputPath! }, observer.Started.ToArray());
        CollectionAssert.AreEqual(new[] { (existing, false), (result.OutputPath!, true) }, observer.Finished.ToArray());
        Assert.IsFalse(observer.OutputExistedBeforePublication);
    }

    private sealed class RecordingPublicationObserver : IImagePublicationObserver
    {
        public List<string> Started { get; } = [];
        public List<(string, bool)> Finished { get; } = [];
        public bool OutputExistedBeforePublication { get; private set; }

        public void PublicationStarting(string path)
        {
            Started.Add(path);
            OutputExistedBeforePublication = File.Exists(path);
        }

        public void PublicationFinished(string path, bool published)
        {
            if (published)
            {
                Assert.IsTrue(File.Exists(path));
                ImageFileIdentity.Read(path);
            }
            Finished.Add((path, published));
        }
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
    public async Task AnimatedPngIsOptimizedWithoutChangingFrameControls()
    {
        string path = Path.Combine(directory, "animated.png");
        byte[] before = CreateAnimatedPng(MagickColors.Red, MagickColors.Blue, 128, 128);
        File.WriteAllBytes(path, before);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None);
        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        byte[] after = File.ReadAllBytes(path);
        Assert.IsTrue(after.Length < before.Length);
        CollectionAssert.AreEqual(ReadAnimationControlChunks(before), ReadAnimationControlChunks(after));
    }

    [TestMethod]
    public async Task AnimatedPngPreservesSeparateFallbackAndPartialFrameControls()
    {
        string path = Path.Combine(directory, "animated-fallback.png");
        byte[] before = CreateAnimatedPngWithFallback();
        File.WriteAllBytes(path, before);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None);
        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        byte[] after = File.ReadAllBytes(path);
        Assert.IsTrue(after.Length < before.Length);
        CollectionAssert.AreEqual(ReadAnimationControlChunks(before), ReadAnimationControlChunks(after));
        Assert.IsTrue(HasSeparateFallback(before));
        Assert.IsTrue(HasSeparateFallback(after));
    }

    [TestMethod]
    public async Task AnimatedPngLossyOptimizationPreservesSeparateFallbackAndFrameControls()
    {
        string path = Path.Combine(directory, "animated-fallback-lossy.png");
        byte[] before = CreateAnimatedPngWithFallback();
        File.WriteAllBytes(path, before);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None,
            new OutputOptions(true, "{name}-optimized"), OptimizationPreset.SmallerFiles);
        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        byte[] candidate = File.ReadAllBytes(result.OutputPath!);
        Assert.IsTrue(candidate.Length < before.Length);
        CollectionAssert.AreEqual(ReadAnimationControlChunks(before), ReadAnimationControlChunks(candidate));
        Assert.IsTrue(HasSeparateFallback(candidate));
    }

    [TestMethod]
    public async Task AnimatedPngMetadataRemovalKeepsAnimationChunks()
    {
        string path = Path.Combine(directory, "animated-metadata.png");
        byte[] before = CreateAnimatedPng(MagickColors.Red, MagickColors.Blue, 128, 128, includeText: true);
        File.WriteAllBytes(path, before);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.RemoveNonessential,
            CancellationToken.None, new OutputOptions(true, "{name}-optimized"));
        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        byte[] candidate = File.ReadAllBytes(result.OutputPath!);
        Assert.IsTrue(candidate.Length < before.Length);
        CollectionAssert.AreEqual(ReadAnimationControlChunks(before), ReadAnimationControlChunks(candidate));
        Assert.IsFalse(HasPngChunk(candidate, "tEXt"));
    }

    [TestMethod]
    public async Task AnimatedPngOverAggregatePixelBudgetIsRejectedBeforeDecode()
    {
        foreach ((string name, byte[] before) in new[]
        {
            ("over-budget-frames.png", CreateOverBudgetAnimatedPng()),
            ("over-budget-fallback.png", CreateOverBudgetFallbackApng())
        })
        {
            string path = Path.Combine(directory, name);
            File.WriteAllBytes(path, before);
            OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None);
            Assert.AreEqual(OptimizationStatus.Unsupported, result.Status, result.Detail);
            Assert.AreEqual("The file exceeds the input size or image dimension limit.", result.Detail);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
        }
    }

    [TestMethod]
    public async Task AnimatedWebPIsOptimizedWithoutChangingAnimationControls()
    {
        string path = Path.Combine(directory, "animated.webp");
        byte[] file = CreateAnimatedWebP();
        File.WriteAllBytes(path, file);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None,
            new OutputOptions(true, "{name}-optimized"), OptimizationPreset.SmallerFiles);
        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        CollectionAssert.AreEqual(file, File.ReadAllBytes(path));
        byte[] candidate = File.ReadAllBytes(result.OutputPath!);
        Assert.IsTrue(candidate.Length < file.Length);
        CollectionAssert.AreEqual(ReadWebPAnimationControlChunks(file), ReadWebPAnimationControlChunks(candidate));
        CollectionAssert.AreEqual(new[] { "VP8L", "VP8 " }, ReadWebPFrameEncodingTypes(file));
    }

    [TestMethod]
    public async Task AnimatedWebPMetadataRemovalKeepsControlsAndClearsXmpFlag()
    {
        string path = Path.Combine(directory, "animated-metadata.webp");
        byte[] before = CreateAnimatedWebP(includeXmp: true);
        File.WriteAllBytes(path, before);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.RemoveNonessential,
            CancellationToken.None, new OutputOptions(true, "{name}-optimized"), OptimizationPreset.SmallerFiles);
        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        byte[] candidate = File.ReadAllBytes(result.OutputPath!);
        Assert.IsTrue(candidate.Length < before.Length);
        CollectionAssert.AreEqual(ReadWebPAnimationControlChunks(before), ReadWebPAnimationControlChunks(candidate));
        Assert.IsFalse(HasWebPChunk(candidate, "XMP "));
        byte flags = ReadWebPChunk(candidate, "VP8X")![0];
        Assert.AreEqual(0, flags & 0x0c);
        Assert.AreEqual(0x12, flags & 0x12);
    }

    [TestMethod]
    public async Task AnimatedWebPWithInvalidFrameFlagsIsRejectedWithoutModification()
    {
        string path = Path.Combine(directory, "bad-animation.webp");
        byte[] before = CreateAnimatedWebP();
        int frameOffset = FindWebPChunk(before, "ANMF");
        before[frameOffset + 8 + 15] |= 0x80;
        File.WriteAllBytes(path, before);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None);
        Assert.AreEqual(OptimizationStatus.Failed, result.Status, result.Detail);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
    }

    [TestMethod]
    [DataRow(OptimizationPreset.Lossless)]
    [DataRow(OptimizationPreset.HighQuality)]
    [DataRow(OptimizationPreset.SmallerFiles)]
    public async Task RecognizedGainMapIsRemovedOnlyWhenRequestedAndMetadataIsStripped(OptimizationPreset preset)
    {
        string path = Path.Combine(directory, "gain-map.jpg");
        byte[] primary = AddIsoGainMapMarker(CreateRandomJpeg(256, 256, 1729), true);
        byte[] secondary = AddIsoGainMapMarker(CreateJpeg(MagickColors.Gray, 48, 48), false);
        byte[] before = CreateMpfJpeg(primary, secondary);
        File.WriteAllBytes(path, before);

        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.RemoveNonessential,
            CancellationToken.None, new OutputOptions(true, "{name}-optimized", RemoveAuxiliaryImages: true), preset);

        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        Assert.IsTrue(result.AuxiliaryImageRemoved);
        StringAssert.Contains(result.Detail, preset switch
        {
            OptimizationPreset.Lossless => "primary pixels",
            OptimizationPreset.HighQuality => "high-quality preset",
            _ => "smaller-files preset"
        });
        StringAssert.Contains(result.Detail, "gain map");
        byte[] candidate = File.ReadAllBytes(result.OutputPath!);
        Assert.IsFalse(MpfJpegOptimizer.HasMpf(candidate));
        Assert.IsTrue(CandidateVerifier.Verify(primary, candidate, ImageFormat.Jpeg,
            MetadataPolicy.RemoveNonessential, CancellationToken.None, preset).Accepted);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
    }

    [TestMethod]
    public async Task GainMapIsRetainedByDefaultWhenMetadataIsStripped()
    {
        string path = Path.Combine(directory, "default-gain-map.jpg");
        byte[] secondary = AddIsoGainMapMarker(CreateJpeg(MagickColors.Gray, 48, 48), false);
        byte[] before = CreateMpfJpeg(AddIsoGainMapMarker(CreateRandomJpeg(256, 256, 1729), true), secondary);
        File.WriteAllBytes(path, before);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.RemoveNonessential,
            CancellationToken.None, new OutputOptions(true, "{name}-optimized"));
        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        Assert.IsFalse(result.AuxiliaryImageRemoved);
        byte[] candidate = File.ReadAllBytes(result.OutputPath!);
        CollectionAssert.AreEqual(secondary, candidate.AsSpan(candidate.Length - secondary.Length).ToArray());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task DuplicateGainMapMarkersDoNotAuthorizeRemoval(bool duplicatePrimary)
    {
        string path = Path.Combine(directory, "duplicate-gain-map.jpg");
        byte[] primary = AddIsoGainMapMarker(CreateRandomJpeg(256, 256, 1729), true);
        byte[] secondary = AddIsoGainMapMarker(CreateJpeg(MagickColors.Gray, 48, 48), false);
        if (duplicatePrimary)
        {
            primary = AddIsoGainMapMarker(primary, true);
        }
        else
        {
            secondary = AddIsoGainMapMarker(secondary, false);
        }

        File.WriteAllBytes(path, CreateMpfJpeg(primary, secondary));
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.RemoveNonessential,
            CancellationToken.None, new OutputOptions(true, "{name}-optimized", RemoveAuxiliaryImages: true));
        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        Assert.IsFalse(result.AuxiliaryImageRemoved);
        byte[] candidate = File.ReadAllBytes(result.OutputPath!);
        CollectionAssert.AreEqual(secondary, candidate.AsSpan(candidate.Length - secondary.Length).ToArray());
    }

    [TestMethod]
    public async Task GainMapIsRetainedWhenMetadataMustBePreserved()
    {
        string path = Path.Combine(directory, "preserved-gain-map.jpg");
        byte[] secondary = AddIsoGainMapMarker(CreateJpeg(MagickColors.Gray, 48, 48), false);
        byte[] before = CreateMpfJpeg(AddIsoGainMapMarker(CreateRandomJpeg(256, 256, 1729), true), secondary);
        File.WriteAllBytes(path, before);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None,
            new OutputOptions(true, "{name}-optimized", RemoveAuxiliaryImages: true));
        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        Assert.IsFalse(result.AuxiliaryImageRemoved);
        StringAssert.Contains(result.Detail, "retained");
        byte[] candidate = File.ReadAllBytes(result.OutputPath!);
        CollectionAssert.AreEqual(secondary, candidate.AsSpan(candidate.Length - secondary.Length).ToArray());
    }

    [TestMethod]
    public async Task InvalidGainMapMetadataDoesNotAuthorizeRemovingSecondary()
    {
        string path = Path.Combine(directory, "invalid-gain-map.jpg");
        byte[] secondary = AddIsoGainMapMarker(CreateJpeg(MagickColors.Gray, 48, 48), false);
        secondary[6 + Encoding.ASCII.GetByteCount("urn:iso:std:iso:ts:21496:-1\0") + 4] = 1;
        byte[] before = CreateMpfJpeg(AddIsoGainMapMarker(CreateRandomJpeg(256, 256, 1729), true), secondary);
        File.WriteAllBytes(path, before);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.RemoveNonessential,
            CancellationToken.None, new OutputOptions(true, "{name}-optimized", RemoveAuxiliaryImages: true));
        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        Assert.IsFalse(result.AuxiliaryImageRemoved);
        byte[] candidate = File.ReadAllBytes(result.OutputPath!);
        CollectionAssert.AreEqual(secondary, candidate.AsSpan(candidate.Length - secondary.Length).ToArray());
    }

    [TestMethod]
    public async Task UnidentifiedSecondaryIsRetainedWhenRemovalIsRequested()
    {
        string path = Path.Combine(directory, "unknown-secondary.jpg");
        byte[] secondary = CreateJpeg(MagickColors.Gray, 48, 48);
        byte[] before = CreateMpfJpeg(CreateRandomJpeg(256, 256, 1729, "comment"), secondary);
        File.WriteAllBytes(path, before);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.RemoveNonessential,
            CancellationToken.None, new OutputOptions(true, "{name}-optimized", RemoveAuxiliaryImages: true));
        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        Assert.IsFalse(result.AuxiliaryImageRemoved);
        StringAssert.Contains(result.Detail, "retained");
        byte[] candidate = File.ReadAllBytes(result.OutputPath!);
        CollectionAssert.AreEqual(secondary, candidate.AsSpan(candidate.Length - secondary.Length).ToArray());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task LosslessJpegPreservesExtendedJfifAndOptimizesPrimary(bool multiPicture)
    {
        string path = Path.Combine(directory, "extended-jfif.jpg");
        byte[] primary = WithExtendedJfifAndApplicationSegments(CreateRandomJpeg(256, 256, 1729));
        byte[] secondary = CreateJpeg(MagickColors.Gray, 48, 48);
        byte[] before = multiPicture ? CreateMpfJpeg(primary, secondary) : primary;
        File.WriteAllBytes(path, before);

        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None,
            new OutputOptions(true, "{name}-optimized"), OptimizationPreset.Lossless);

        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        byte[] candidate = File.ReadAllBytes(result.OutputPath!);
        Assert.IsTrue(candidate.Length < before.Length);
        if (multiPicture)
        {
            CollectionAssert.AreEqual(secondary, candidate.AsSpan(candidate.Length - secondary.Length).ToArray());
        }
        else
        {
            Assert.IsTrue(CandidateVerifier.Verify(before, candidate, ImageFormat.Jpeg, MetadataPolicy.Preserve).Accepted);
        }
    }

    [TestMethod]
    public async Task MpfJpegOptimizesPrimaryAndPreservesSecondaryImageBytes()
    {
        string path = Path.Combine(directory, "multi-picture.jpg");
        byte[] secondary = CreateJpeg(MagickColors.Gray, 48, 48);
        byte[] before = CreateMpfJpeg(CreateRandomJpeg(256, 256, 1729), secondary);
        File.WriteAllBytes(path, before);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None,
            new OutputOptions(true, "{name}-optimized"), OptimizationPreset.SmallerFiles);
        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
        byte[] candidate = File.ReadAllBytes(result.OutputPath!);
        Assert.IsTrue(candidate.Length < before.Length);
        CollectionAssert.AreEqual(secondary, candidate.AsSpan(candidate.Length - secondary.Length).ToArray());
        for (int entryIndex = 0; entryIndex < 2; entryIndex++)
        {
            int tableEntry = 6 + 54 + entryIndex * 16;
            CollectionAssert.AreEqual(before.AsSpan(tableEntry, 4).ToArray(),
                candidate.AsSpan(tableEntry, 4).ToArray());
            CollectionAssert.AreEqual(before.AsSpan(tableEntry + 12, 4).ToArray(),
                candidate.AsSpan(tableEntry + 12, 4).ToArray());
        }
    }

    [TestMethod]
    public async Task MpfJpegWithOutOfBoundsSecondaryOffsetIsRejectedWithoutModification()
    {
        string path = Path.Combine(directory, "bad-multi-picture.jpg");
        byte[] before = CreateMpfJpeg(CreateJpeg(MagickColors.Red, 48, 48),
            CreateJpeg(MagickColors.Gray, 24, 24));
        BinaryPrimitives.WriteUInt32LittleEndian(before.AsSpan(84, 4), uint.MaxValue);
        File.WriteAllBytes(path, before);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None);
        Assert.AreEqual(OptimizationStatus.Failed, result.Status, result.Detail);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
    }

    [TestMethod]
    public async Task MpfJpegMetadataRemovalDoesNotChangeSecondaryMetadataBytes()
    {
        string path = Path.Combine(directory, "multi-picture-metadata.jpg");
        byte[] secondary = CreateJpegWithComment(MagickColors.Gray, 48, 48, "secondary metadata stays opaque");
        byte[] before = CreateMpfJpeg(CreateRandomJpeg(256, 256, 1729, "primary comment removed"), secondary);
        File.WriteAllBytes(path, before);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.RemoveNonessential,
            CancellationToken.None, new OutputOptions(true, "{name}-optimized"), OptimizationPreset.SmallerFiles);
        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        byte[] candidate = File.ReadAllBytes(result.OutputPath!);
        CollectionAssert.AreEqual(secondary, candidate.AsSpan(candidate.Length - secondary.Length).ToArray());
    }

    [TestMethod]
    public async Task MpfJpegAggregatePixelBudgetIncludesSecondaryImages()
    {
        string path = Path.Combine(directory, "over-budget-multi-picture.jpg");
        byte[] before = CreateMpfJpeg(CreateJpeg(MagickColors.Red, 24, 24),
            CreateJpeg(MagickColors.Gray, 24, 24));
        SetJpegFrameDimensions(before, 0, 5000, 4200);
        int primarySize = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(before.AsSpan(6 + 54 + 4, 4)));
        int secondaryStart = primarySize;
        SetJpegFrameDimensions(before, secondaryStart, 5000, 4200);
        Assert.AreEqual((5000, 4200), ReadJpegFrameDimensions(before, 0));
        Assert.AreEqual((5000, 4200), ReadJpegFrameDimensions(before, secondaryStart));
        File.WriteAllBytes(path, before);
        OptimizationResult result = await service.OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None);
        Assert.AreEqual(OptimizationStatus.Unsupported, result.Status, result.Detail);
        Assert.AreEqual("The file exceeds the input size or image dimension limit.", result.Detail);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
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

    private static byte[] CreateAnimatedPng(MagickColor firstColor, MagickColor secondColor, uint width, uint height,
        bool includeText = false)
    {
        byte[] first = CreateUncompressedPng(firstColor, width, height);
        byte[] second = CreateUncompressedPng(secondColor, width, height);
        using MemoryStream output = new();
        output.Write(first.AsSpan(0, 33));
        WritePngChunksBeforeData(output, first);
        if (includeText)
        {
            WriteChunk(output, "tEXt", Encoding.ASCII.GetBytes("Comment\0synthetic test metadata"));
        }

        WriteChunk(output, "acTL", [0, 0, 0, 2, 0, 0, 0, 0]);
        WriteChunk(output, "fcTL", CreateFrameControl(0, width, height, 1, 100, 1, 0));
        WriteChunk(output, "IDAT", ReadPngImageData(first));
        WriteChunk(output, "fcTL", CreateFrameControl(1, width, height, 7, 100, 2, 1));
        byte[] frameData = ReadPngImageData(second);
        byte[] frame = new byte[frameData.Length + 4];
        BinaryPrimitives.WriteUInt32BigEndian(frame, 2);
        frameData.CopyTo(frame, 4);
        WriteChunk(output, "fdAT", frame);
        WriteChunk(output, "IEND", []);
        return output.ToArray();
    }

    private static byte[] CreateOverBudgetAnimatedPng()
    {
        const uint width = 5000;
        const uint height = 4001;
        using MemoryStream output = new();
        output.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        byte[] header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 2;
        WriteChunk(output, "IHDR", header);
        WriteChunk(output, "acTL", [0, 0, 0, 2, 0, 0, 0, 0]);
        WriteChunk(output, "fcTL", CreateFrameControl(0, width, height, 1, 100, 0, 0));
        WriteChunk(output, "IDAT", []);
        WriteChunk(output, "fcTL", CreateFrameControl(1, width, height, 1, 100, 0, 0));
        WriteFrameData(output, 2, [0]);
        WriteChunk(output, "IEND", []);
        return output.ToArray();
    }

    private static byte[] CreateOverBudgetFallbackApng()
    {
        const uint width = 4000;
        const uint height = 3400;
        using MemoryStream output = new();
        output.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        byte[] header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 2;
        WriteChunk(output, "IHDR", header);
        WriteChunk(output, "acTL", [0, 0, 0, 2, 0, 0, 0, 0]);
        WriteChunk(output, "IDAT", []);
        WriteChunk(output, "fcTL", CreateFrameControl(0, width, height, 1, 100, 0, 0));
        WriteFrameData(output, 1, [0]);
        WriteChunk(output, "fcTL", CreateFrameControl(2, width, height, 1, 100, 1, 0));
        WriteFrameData(output, 3, [0]);
        WriteChunk(output, "IEND", []);
        return output.ToArray();
    }

    private static byte[] CreateAnimatedPngWithFallback()
    {
        byte[] fallback = CreateUncompressedPng(MagickColors.Red, 128, 128);
        byte[] firstFrame = CreateUncompressedPng(MagickColors.Blue, 64, 64);
        byte[] secondFrame = CreateUncompressedPng(MagickColors.Green, 64, 64);
        using MemoryStream output = new();
        output.Write(fallback.AsSpan(0, 33));
        WritePngChunksBeforeData(output, fallback);
        WriteChunk(output, "acTL", [0, 0, 0, 2, 0, 0, 0, 1]);
        WriteChunk(output, "IDAT", ReadPngImageData(fallback));
        WriteChunk(output, "fcTL", CreateFrameControl(0, 64, 64, 3, 200, 1, 0, 0, 0));
        WriteFrameData(output, 1, ReadPngImageData(firstFrame));
        WriteChunk(output, "fcTL", CreateFrameControl(2, 64, 64, 1, 0, 2, 1, 64, 64));
        WriteFrameData(output, 3, ReadPngImageData(secondFrame));
        WriteChunk(output, "IEND", []);
        return output.ToArray();
    }

    private static void WriteFrameData(Stream output, uint sequence, byte[] compressed)
    {
        byte[] payload = new byte[compressed.Length + 4];
        BinaryPrimitives.WriteUInt32BigEndian(payload, sequence);
        compressed.CopyTo(payload, 4);
        WriteChunk(output, "fdAT", payload);
    }

    private static byte[] CreateAnimatedWebP(bool includeXmp = false)
    {
        byte[] first = CreateRandomLosslessWebPFrame(128, 128, 1729, alpha: true);
        byte[] second = CreateRandomLossyWebPFrame(128, 128, 9182);
        using MemoryStream output = new();
        output.Write("RIFF"u8);
        output.Write(new byte[4]);
        output.Write("WEBP"u8);
        byte[] header = new byte[10];
        header[0] = (byte)(0x12 | (includeXmp ? 0x04 : 0));
        WriteUInt24LittleEndian(header.AsSpan(4, 3), 127);
        WriteUInt24LittleEndian(header.AsSpan(7, 3), 127);
        WriteWebPChunk(output, "VP8X", header);
        WriteWebPChunk(output, "ANIM", [0x11, 0x22, 0x33, 0x44, 4, 0]);
        WriteWebPFrame(output, first, 1, 0x02);
        WriteWebPFrame(output, second, 7, 0x01);
        if (includeXmp)
        {
            WriteWebPChunk(output, "XMP ", Enumerable.Repeat((byte)'x', 64 * 1024).ToArray());
        }

        byte[] result = output.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), (uint)result.Length - 8);
        return result;
    }

    private static byte[] CreateRandomLosslessWebPFrame(uint width, uint height, uint seed, bool alpha = false)
    {
        using MagickImage image = new(alpha ? MagickColors.Transparent : MagickColors.Black, width, height);
        image.Depth = 8;
        using (IPixelCollection<ushort> pixels = image.GetPixels())
        {
            uint random = seed;
            for (int y = 0; y < (int)height; y++)
            {
                for (int x = 0; x < (int)width; x++)
                {
                    random = unchecked(random * 1664525 + 1013904223);
                    ushort red = (ushort)((random >> 24) * 257);
                    ushort green = (ushort)(((random >> 16) & 255) * 257);
                    ushort blue = (ushort)(((random >> 8) & 255) * 257);
                    if (alpha)
                    {
                        ushort opacity = (ushort)((x + y) % 5 == 0 ? 0 : 65535);
                        pixels.SetPixel(x, y, [red, green, blue, opacity]);
                    }
                    else
                    {
                        pixels.SetPixel(x, y, [red, green, blue]);
                    }
                }
            }
        }

        return image.ToByteArray(new WebPWriteDefines { Lossless = true, Exact = true, Method = 0 });
    }

    private static byte[] CreateRandomLossyWebPFrame(uint width, uint height, uint seed)
    {
        using MagickImage image = new(MagickColors.Black, width, height);
        image.Depth = 8;
        using (IPixelCollection<ushort> pixels = image.GetPixels())
        {
            uint random = seed;
            for (int y = 0; y < (int)height; y++)
            {
                for (int x = 0; x < (int)width; x++)
                {
                    random = unchecked(random * 1664525 + 1013904223);
                    pixels.SetPixel(x, y, [(ushort)((random >> 24) * 257),
                        (ushort)(((random >> 16) & 255) * 257), (ushort)(((random >> 8) & 255) * 257)]);
                }
            }
        }

        image.Quality = 100;
        return image.ToByteArray(new WebPWriteDefines { Lossless = false, Exact = true, AlphaQuality = 100, Method = 0 });
    }

    private static string[] ReadWebPFrameEncodingTypes(byte[] webp)
    {
        List<string> types = [];
        int offset = 12;
        while (offset <= webp.Length - 8)
        {
            int size = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(webp.AsSpan(offset + 4, 4)));
            if (Encoding.ASCII.GetString(webp, offset, 4) == "ANMF")
            {
                int nested = offset + 8 + 16;
                int end = offset + 8 + size;
                while (nested <= end - 8)
                {
                    string type = Encoding.ASCII.GetString(webp, nested, 4);
                    int nestedSize = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(webp.AsSpan(nested + 4, 4)));
                    if (type is "VP8 " or "VP8L")
                    {
                        types.Add(type);
                    }

                    nested += 8 + nestedSize + (nestedSize & 1);
                }
            }

            offset += 8 + size + (size & 1);
        }

        return types.ToArray();
    }

    private static byte[] AddIsoGainMapMarker(byte[] jpeg, bool primary)
    {
        byte[] signature = Encoding.ASCII.GetBytes("urn:iso:std:iso:ts:21496:-1\0");
        byte[] metadata = new byte[primary ? 4 : 61];
        if (!primary)
        {
            for (int position = 9; position < metadata.Length; position += 8)
            {
                BinaryPrimitives.WriteUInt32BigEndian(metadata.AsSpan(position, 4), 1);
            }
            BinaryPrimitives.WriteUInt32BigEndian(metadata.AsSpan(37, 4), 1);
        }

        using MemoryStream output = new();
        output.Write(jpeg.AsSpan(0, 2));
        output.WriteByte(0xff);
        output.WriteByte(0xe2);
        byte[] length = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(length, checked((ushort)(2 + signature.Length + metadata.Length)));
        output.Write(length);
        output.Write(signature);
        output.Write(metadata);
        output.Write(jpeg.AsSpan(2));
        return output.ToArray();
    }

    private static byte[] WithExtendedJfifAndApplicationSegments(byte[] jpeg)
    {
        Assert.IsTrue(jpeg.AsSpan(2, 4).SequenceEqual(new byte[] { 0xff, 0xe0, 0, 16 }));
        using MemoryStream output = new();
        output.Write(jpeg.AsSpan(0, 4));
        output.Write(new byte[] { 0, 20 });
        output.Write(jpeg.AsSpan(6, 14));
        output.Write(new byte[] { 1, 2, 3, 4 });
        output.Write(new byte[] { 0xff, 0xe2, 0, 8, 1, 2, 3, 4, 5, 6 });
        output.Write(new byte[] { 0xff, 0xe2, 0, 8, 7, 8, 9, 10, 11, 12 });
        output.Write(jpeg.AsSpan(20));
        return output.ToArray();
    }

    private static byte[] CreateRandomJpeg(uint width, uint height, uint seed, string? comment = null)
    {
        using MagickImage image = new(MagickColors.Black, width, height);
        image.Depth = 8;
        using (IPixelCollection<ushort> pixels = image.GetPixels())
        {
            uint random = seed;
            for (int y = 0; y < (int)height; y++)
            {
                for (int x = 0; x < (int)width; x++)
                {
                    random = unchecked(random * 1664525 + 1013904223);
                    pixels.SetPixel(x, y, [(ushort)((random >> 24) * 257),
                        (ushort)(((random >> 16) & 255) * 257), (ushort)(((random >> 8) & 255) * 257)]);
                }
            }
        }

        if (comment is not null)
        {
            image.SetAttribute("comment", comment);
        }

        image.Quality = 100;
        return image.ToByteArray(new JpegWriteDefines { OptimizeCoding = false });
    }

    private static byte[] CreateJpeg(MagickColor color, uint width, uint height)
    {
        using MagickImage image = new(color, width, height);
        return image.ToByteArray(MagickFormat.Jpeg);
    }

    private static byte[] CreateJpegWithComment(MagickColor color, uint width, uint height, string comment)
    {
        using MagickImage image = new(color, width, height);
        image.SetAttribute("comment", comment);
        return image.ToByteArray(MagickFormat.Jpeg);
    }

    private static byte[] CreateMpfJpeg(byte[] primary, byte[] secondary)
    {
        byte[] payload = new byte[86];
        "MPF\0"u8.CopyTo(payload);
        Span<byte> tiff = payload.AsSpan(4);
        "II"u8.CopyTo(tiff);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff[2..], 42);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff[4..], 8);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff[8..], 3);
        int firstEntry = 10;
        BinaryPrimitives.WriteUInt16LittleEndian(tiff[firstEntry..], 0xb000);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff[(firstEntry + 2)..], 7);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff[(firstEntry + 4)..], 4);
        "0100"u8.CopyTo(tiff[(firstEntry + 8)..]);
        int countEntry = firstEntry + 12;
        BinaryPrimitives.WriteUInt16LittleEndian(tiff[countEntry..], 0xb001);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff[(countEntry + 2)..], 4);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff[(countEntry + 4)..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff[(countEntry + 8)..], 2);
        int tableEntry = countEntry + 12;
        BinaryPrimitives.WriteUInt16LittleEndian(tiff[tableEntry..], 0xb002);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff[(tableEntry + 2)..], 7);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff[(tableEntry + 4)..], 32);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff[(tableEntry + 8)..], 50);
        int entryTable = 54;
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(entryTable), 0x00030000);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(entryTable + 4), (uint)(primary.Length + 90));
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(entryTable + 8), 0);
        int secondEntry = entryTable + 16;
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(secondEntry), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(secondEntry + 4), (uint)secondary.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(secondEntry + 8), (uint)(primary.Length + 90 - 10));

        using MemoryStream output = new();
        output.Write(primary.AsSpan(0, 2));
        output.Write([0xff, 0xe2]);
        Span<byte> segmentLength = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(segmentLength, (ushort)(payload.Length + 2));
        output.Write(segmentLength);
        output.Write(payload);
        output.Write(primary.AsSpan(2));
        output.Write(secondary);
        return output.ToArray();
    }

    private static void SetJpegFrameDimensions(byte[] jpeg, int start, uint width, uint height)
    {
        int offset = start + 2;
        while (offset <= jpeg.Length - 10)
        {
            if (jpeg[offset] != 0xff)
            {
                offset++;
                continue;
            }

            byte marker = jpeg[offset + 1];
            if (marker is 0xc0 or 0xc1 or 0xc2)
            {
                BinaryPrimitives.WriteUInt16BigEndian(jpeg.AsSpan(offset + 5, 2), checked((ushort)height));
                BinaryPrimitives.WriteUInt16BigEndian(jpeg.AsSpan(offset + 7, 2), checked((ushort)width));
                return;
            }

            if (marker is 0xd8 or 0xd9)
            {
                break;
            }

            int size = BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(offset + 2, 2));
            offset += size + 2;
        }

        Assert.Fail("JPEG frame header was not found.");
    }

    private static (int Width, int Height) ReadJpegFrameDimensions(byte[] jpeg, int start)
    {
        int offset = start + 2;
        while (offset <= jpeg.Length - 10)
        {
            if (jpeg[offset] != 0xff)
            {
                offset++;
                continue;
            }

            byte marker = jpeg[offset + 1];
            if (marker is 0xc0 or 0xc1 or 0xc2)
            {
                int height = BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(offset + 5, 2));
                int width = BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(offset + 7, 2));
                return (width, height);
            }

            if (marker is 0xd8 or 0xd9)
            {
                break;
            }

            int size = BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(offset + 2, 2));
            offset += size + 2;
        }

        Assert.Fail("JPEG frame header was not found.");
        return default;
    }

    private static void WriteWebPFrame(Stream output, byte[] staticWebP, uint duration, byte flags)
    {
        byte[] frameData = ExtractWebPImageChunks(staticWebP);
        byte[] payload = new byte[16 + frameData.Length];
        WriteUInt24LittleEndian(payload.AsSpan(6, 3), 127);
        WriteUInt24LittleEndian(payload.AsSpan(9, 3), 127);
        WriteUInt24LittleEndian(payload.AsSpan(12, 3), duration);
        payload[15] = flags;
        frameData.CopyTo(payload, 16);
        WriteWebPChunk(output, "ANMF", payload);
    }

    private static byte[] ExtractWebPImageChunks(byte[] webp)
    {
        using MemoryStream output = new();
        int offset = 12;
        while (offset <= webp.Length - 8)
        {
            int size = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(webp.AsSpan(offset + 4, 4)));
            string type = Encoding.ASCII.GetString(webp, offset, 4);
            int total = 8 + size + (size & 1);
            if (type is "ALPH" or "VP8 " or "VP8L")
            {
                output.Write(webp.AsSpan(offset, total));
            }

            offset += total;
        }

        return output.ToArray();
    }

    private static void WriteWebPChunk(Stream output, string type, byte[] payload)
    {
        output.Write(Encoding.ASCII.GetBytes(type));
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)payload.Length);
        output.Write(size);
        output.Write(payload);
        if ((payload.Length & 1) != 0)
        {
            output.WriteByte(0);
        }
    }

    private static void WriteUInt24LittleEndian(Span<byte> destination, uint value)
    {
        destination[0] = (byte)value;
        destination[1] = (byte)(value >> 8);
        destination[2] = (byte)(value >> 16);
    }

    private static byte[][] ReadWebPAnimationControlChunks(byte[] webp)
    {
        List<byte[]> chunks = [];
        int offset = 12;
        while (offset <= webp.Length - 8)
        {
            int size = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(webp.AsSpan(offset + 4, 4)));
            string type = Encoding.ASCII.GetString(webp, offset, 4);
            if (type is "VP8X" or "ANIM")
            {
                byte[] control = webp.AsSpan(offset, 8 + size + (size & 1)).ToArray();
                if (type == "VP8X")
                {
                    control[8] &= 0xf3;
                }

                chunks.Add(control);
            }
            else if (type == "ANMF")
            {
                chunks.Add(webp.AsSpan(offset + 8, 16).ToArray());
            }

            offset += 8 + size + (size & 1);
        }

        return chunks.ToArray();
    }

    private static bool HasWebPChunk(byte[] webp, string expectedType) =>
        ReadWebPChunk(webp, expectedType) is not null;

    private static byte[]? ReadWebPChunk(byte[] webp, string expectedType)
    {
        int offset = 12;
        while (offset <= webp.Length - 8)
        {
            int size = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(webp.AsSpan(offset + 4, 4)));
            if (Encoding.ASCII.GetString(webp, offset, 4) == expectedType)
            {
                return webp.AsSpan(offset + 8, size).ToArray();
            }

            offset += 8 + size + (size & 1);
        }

        return null;
    }

    private static int FindWebPChunk(byte[] webp, string expectedType)
    {
        int offset = 12;
        while (offset <= webp.Length - 8)
        {
            int size = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(webp.AsSpan(offset + 4, 4)));
            if (Encoding.ASCII.GetString(webp, offset, 4) == expectedType)
            {
                return offset;
            }

            offset += 8 + size + (size & 1);
        }

        return -1;
    }

    private static byte[] CreateUncompressedPng(MagickColor color, uint width, uint height)
    {
        using MagickImage image = new(color, width, height);
        return image.ToByteArray(new PngWriteDefines { CompressionLevel = 0 });
    }

    private static byte[] ReadPngImageData(byte[] png)
    {
        using MemoryStream data = new();
        int offset = 8;
        while (offset <= png.Length - 12)
        {
            int size = checked((int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset, 4)));
            if (Encoding.ASCII.GetString(png, offset + 4, 4) == "IDAT")
            {
                data.Write(png.AsSpan(offset + 8, size));
            }

            if (Encoding.ASCII.GetString(png, offset + 4, 4) == "IEND")
            {
                break;
            }

            offset += size + 12;
        }

        return data.ToArray();
    }

    private static void WritePngChunksBeforeData(Stream output, byte[] png)
    {
        int offset = 33;
        while (offset <= png.Length - 12)
        {
            int size = checked((int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset, 4)));
            string type = Encoding.ASCII.GetString(png, offset + 4, 4);
            if (type == "IDAT")
            {
                break;
            }

            output.Write(png.AsSpan(offset, size + 12));
            offset += size + 12;
        }
    }

    private static byte[] CreateFrameControl(uint sequence, uint width, uint height, ushort delayNumerator,
        ushort delayDenominator, byte dispose, byte blend, uint x = 0, uint y = 0)
    {
        byte[] frame = new byte[26];
        BinaryPrimitives.WriteUInt32BigEndian(frame, sequence);
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(4), width);
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(8), height);
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(12), x);
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(16), y);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(20), delayNumerator);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(22), delayDenominator);
        frame[24] = dispose;
        frame[25] = blend;
        return frame;
    }

    private static byte[][] ReadAnimationControlChunks(byte[] png)
    {
        List<byte[]> chunks = [];
        int offset = 8;
        while (offset <= png.Length - 12)
        {
            int size = checked((int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset, 4)));
            string type = Encoding.ASCII.GetString(png, offset + 4, 4);
            if (type is "acTL" or "fcTL")
            {
                chunks.Add(png.AsSpan(offset, size + 12).ToArray());
            }

            if (type == "IEND")
            {
                break;
            }

            offset += size + 12;
        }

        return chunks.ToArray();
    }

    private static bool HasSeparateFallback(byte[] png)
    {
        int offset = 8;
        int dataIndex = -1;
        int frameControlIndex = -1;
        int chunkIndex = 0;
        while (offset <= png.Length - 12)
        {
            int size = checked((int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset, 4)));
            string type = Encoding.ASCII.GetString(png, offset + 4, 4);
            if (type == "IDAT" && dataIndex < 0)
            {
                dataIndex = chunkIndex;
            }
            else if (type == "fcTL" && frameControlIndex < 0)
            {
                frameControlIndex = chunkIndex;
            }

            if (type == "IEND")
            {
                break;
            }

            offset += size + 12;
            chunkIndex++;
        }

        return dataIndex >= 0 && frameControlIndex > dataIndex;
    }

    private static bool HasPngChunk(byte[] png, string expectedType)
    {
        int offset = 8;
        while (offset <= png.Length - 12)
        {
            int size = checked((int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset, 4)));
            if (Encoding.ASCII.GetString(png, offset + 4, 4) == expectedType)
            {
                return true;
            }

            if (Encoding.ASCII.GetString(png, offset + 4, 4) == "IEND")
            {
                break;
            }

            offset += size + 12;
        }

        return false;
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
