using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using ImageMagick;
using ImageOptimizer.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ImageOptimizer.Core.Tests;

[TestClass]
public sealed class MetadataRemovalTests
{
    private string directory = null!;

    [TestInitialize]
    public void Initialize()
    {
        directory = Path.Combine(Directory.GetCurrentDirectory(), "metadata-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(directory, true);

    [TestMethod]
    public async Task PngRemovesOnlyTimestampAndPlainComment()
    {
        string path = Path.Combine(directory, "image.png");
        byte[] before = MakePngWithMetadata();
        File.WriteAllBytes(path, before);
        OptimizationResult result = await new ImageOptimizationService().OptimizeAsync(path, MetadataPolicy.RemoveNonessential, CancellationToken.None);
        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        byte[] after = File.ReadAllBytes(path);
        Assert.IsTrue(after.Length < before.Length);
        Assert.IsTrue(CandidateVerifier.Verify(before, after, ImageFormat.Png, MetadataPolicy.RemoveNonessential).Accepted);
        Assert.IsFalse(CandidateVerifier.Verify(before, after, ImageFormat.Png, MetadataPolicy.Preserve).Accepted);
        Assert.AreEqual(0, CountPngChunk(after, "tIME"));
        Assert.AreEqual(0, CountPngText(after, "Comment"));
        Assert.AreEqual(1, CountPngText(after, "Description"));
        Assert.AreEqual(1, CountPngChunk(after, "iCCP"));
        Assert.AreEqual(1, CountPngChunk(after, "eXIf"));
        Assert.AreEqual(CountPngChunk(before, "iTXt"), CountPngChunk(after, "iTXt"));
        Assert.AreEqual(CountPngChunk(before, "zTXt"), CountPngChunk(after, "zTXt"));
        Assert.AreEqual(1, CountPngChunk(after, "prIv"));
        Assert.HasCount(1, Directory.GetFiles(directory));
    }

    [TestMethod]
    public async Task JpegRemovesCommentsButPreservesExifAndIcc()
    {
        string path = Path.Combine(directory, "image.jpg");
        byte[] before = MakeJpegWithMetadata();
        File.WriteAllBytes(path, before);
        OptimizationResult result = await new ImageOptimizationService().OptimizeAsync(path, MetadataPolicy.RemoveNonessential, CancellationToken.None);
        Assert.AreEqual(OptimizationStatus.Optimized, result.Status, result.Detail);
        byte[] after = File.ReadAllBytes(path);
        Assert.IsTrue(after.Length < before.Length);
        Assert.IsTrue(CandidateVerifier.Verify(before, after, ImageFormat.Jpeg, MetadataPolicy.RemoveNonessential).Accepted);
        Assert.IsFalse(CandidateVerifier.Verify(before, after, ImageFormat.Jpeg, MetadataPolicy.Preserve).Accepted);
        Assert.IsTrue(after.AsSpan().IndexOf("Exif\0\0"u8) >= 0);
        Assert.IsTrue(after.AsSpan().IndexOf("ICC_PROFILE\0"u8) >= 0);
        Assert.IsTrue(after.AsSpan().IndexOf("http://ns.adobe.com/xap/1.0/\0"u8) >= 0);
        Assert.IsTrue(after.AsSpan().IndexOf("unneeded comment"u8) < 0);
        Assert.IsTrue(after.AsSpan().IndexOf("post-scan comment"u8) < 0);
        Assert.HasCount(1, Directory.GetFiles(directory));
    }

    [TestMethod]
    public void VerifierRejectsChangesToRetainedOrAddedMetadata()
    {
        byte[] original = MakePngWithMetadata();
        byte[] stripped = MetadataRemoval.Remove(original, ImageFormat.Png, out int removed);
        Assert.IsTrue(removed >= 2);
        Assert.IsTrue(CandidateVerifier.Verify(original, stripped, ImageFormat.Png, MetadataPolicy.RemoveNonessential).Accepted);

        byte[] changed = (byte[])stripped.Clone();
        int description = changed.AsSpan().IndexOf("Description\0keep"u8);
        Assert.IsTrue(description >= 0);
        using MemoryStream replacement = new();
        WriteChunk(replacement, "tEXt", Encoding.ASCII.GetBytes("Description\0Xeep"));
        replacement.ToArray().CopyTo(changed, description - 8);
        Assert.IsFalse(CandidateVerifier.Verify(original, changed, ImageFormat.Png, MetadataPolicy.RemoveNonessential).Accepted);

        byte[] added = InsertPngChunk(stripped, "tEXt", Encoding.ASCII.GetBytes("Comment\0new"));
        Assert.IsFalse(CandidateVerifier.Verify(original, added, ImageFormat.Png, MetadataPolicy.RemoveNonessential).Accepted);
    }

    [TestMethod]
    public async Task NoProvenRemovableMetadataIsExplicitlySkipped()
    {
        string path = Path.Combine(directory, "image.webp");
        using MagickImage image = new(MagickColors.Red, 8, 8);
        image.Write(path, MagickFormat.WebP);
        byte[] before = File.ReadAllBytes(path);
        OptimizationResult result = await new ImageOptimizationService().OptimizeAsync(path, MetadataPolicy.RemoveNonessential, CancellationToken.None);
        Assert.AreEqual(OptimizationStatus.Unverifiable, result.Status, result.Detail);
        StringAssert.Contains(result.Detail, "safely removed");
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
    }

    [TestMethod]
    public async Task JpegWithoutCommentsIsExplicitlySkippedUnderRemovalPolicy()
    {
        string path = Path.Combine(directory, "no-comment.jpg");
        using MagickImage image = new(MagickColors.Red, 8, 8);
        byte[] before = image.ToByteArray(MagickFormat.Jpeg);
        MetadataRemoval.Remove(before, ImageFormat.Jpeg, out int removed);
        Assert.AreEqual(0, removed);
        File.WriteAllBytes(path, before);
        OptimizationResult result = await new ImageOptimizationService().OptimizeAsync(path, MetadataPolicy.RemoveNonessential, CancellationToken.None);
        Assert.AreEqual(OptimizationStatus.Unverifiable, result.Status, result.Detail);
        StringAssert.Contains(result.Detail, "safely removed");
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
    }

    [TestMethod]
    public async Task PreservePolicyKeepsRemovablePngChunks()
    {
        string path = Path.Combine(directory, "preserve.png");
        byte[] before = MakePngWithMetadata();
        File.WriteAllBytes(path, before);
        OptimizationResult result = await new ImageOptimizationService().OptimizeAsync(path, MetadataPolicy.Preserve, CancellationToken.None);
        Assert.IsTrue(result.Status is OptimizationStatus.Optimized or OptimizationStatus.NotSmaller or OptimizationStatus.Unverifiable, result.Detail);
        byte[] after = File.ReadAllBytes(path);
        Assert.IsTrue(CandidateVerifier.Verify(before, after, ImageFormat.Png, MetadataPolicy.Preserve).Accepted);
        Assert.AreEqual(1, CountPngText(after, "Comment"));
        Assert.AreEqual(CountPngChunk(before, "tIME"), CountPngChunk(after, "tIME"));
    }

    private static byte[] MakePngWithMetadata()
    {
        using MagickImage image = new(MagickColors.Red, 8, 8);
        image.SetProfile(ColorProfiles.AdobeRGB1998);
        byte[] png = image.ToByteArray(MagickFormat.Png);
        png = InsertPngChunk(png, "tIME", [0x07, 0xe9, 1, 2, 3, 4, 5]);
        png = InsertPngChunk(png, "tEXt", Encoding.ASCII.GetBytes("Comment\0remove"));
        png = InsertPngChunk(png, "tEXt", Encoding.ASCII.GetBytes("Description\0keep"));
        using MemoryStream compressedComment = new();
        compressedComment.Write("Comment\0\0"u8);
        using (ZLibStream compressor = new(compressedComment, CompressionLevel.Optimal, true))
        {
            compressor.Write("keep compressed comment"u8);
        }

        png = InsertPngChunk(png, "zTXt", compressedComment.ToArray());
        png = InsertPngChunk(png, "iTXt", Encoding.UTF8.GetBytes("Comment\0\0\0\0\0keep international comment"));
        png = InsertPngChunk(png, "eXIf", ExifTiff());
        png = InsertPngChunk(png, "prIv", "unknown"u8.ToArray());
        return InsertPngChunk(png, "iTXt", Encoding.UTF8.GetBytes("XML:com.adobe.xmp\0\0\0\0\0<xmp/>"));
    }

    private static byte[] MakeJpegWithMetadata()
    {
        using MagickImage image = new(MagickColors.Blue, 16, 16);
        image.SetProfile(ColorProfiles.SRGB);
        byte[] jpeg = image.ToByteArray(MagickFormat.Jpeg);
        byte[] exif = "Exif\0\0"u8.ToArray().Concat(ExifTiff()).ToArray();
        jpeg = InsertJpegSegment(jpeg, 0xe1, exif);
        jpeg = InsertJpegSegment(jpeg, 0xe1, Encoding.ASCII.GetBytes("http://ns.adobe.com/xap/1.0/\0<xmp/>"));
        jpeg = InsertJpegSegment(jpeg, 0xfe, "unneeded comment"u8.ToArray());
        byte[] comment = "post-scan comment"u8.ToArray();
        using MemoryStream output = new();
        output.Write(jpeg.AsSpan(0, jpeg.Length - 2));
        output.Write([0xff, 0xfe, 0, (byte)(comment.Length + 2)]);
        output.Write(comment);
        output.Write(jpeg.AsSpan(jpeg.Length - 2));
        return output.ToArray();
    }

    private static byte[] ExifTiff() =>
    [
        0x49, 0x49, 0x2a, 0, 8, 0, 0, 0,
        1, 0, 0x12, 1, 3, 0, 1, 0, 0, 0, 6, 0, 0, 0, 0, 0, 0, 0
    ];

    private static byte[] InsertJpegSegment(byte[] jpeg, byte marker, byte[] payload)
    {
        byte[] output = new byte[jpeg.Length + payload.Length + 4];
        jpeg.AsSpan(0, 2).CopyTo(output);
        output[2] = 0xff;
        output[3] = marker;
        BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(4), checked((ushort)(payload.Length + 2)));
        payload.CopyTo(output, 6);
        jpeg.AsSpan(2).CopyTo(output.AsSpan(payload.Length + 6));
        return output;
    }

    private static byte[] InsertPngChunk(byte[] png, string type, byte[] payload)
    {
        using MemoryStream output = new();
        output.Write(png.AsSpan(0, 33));
        WriteChunk(output, type, payload);
        output.Write(png.AsSpan(33));
        return output.ToArray();
    }

    private static int CountPngChunk(byte[] png, string type)
    {
        int count = 0;
        for (int position = 8; position < png.Length;)
        {
            int size = checked((int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(position)));
            if (Encoding.ASCII.GetString(png, position + 4, 4) == type)
            {
                count++;
            }

            position += size + 12;
        }

        return count;
    }

    private static int CountPngText(byte[] png, string keyword)
    {
        int count = 0;
        for (int position = 8; position < png.Length;)
        {
            int size = checked((int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(position)));
            if (png.AsSpan(position + 4, 4).SequenceEqual("tEXt"u8) &&
                png.AsSpan(position + 8, size).StartsWith(Encoding.ASCII.GetBytes(keyword + "\0")))
            {
                count++;
            }

            position += size + 12;
        }

        return count;
    }

    private static void WriteChunk(Stream stream, string name, byte[] payload)
    {
        byte[] type = Encoding.ASCII.GetBytes(name);
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(number, (uint)payload.Length);
        stream.Write(number);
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

        BinaryPrimitives.WriteUInt32BigEndian(number, ~crc);
        stream.Write(number);
    }
}
