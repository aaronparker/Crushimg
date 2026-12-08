using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using ImageMagick;
using ImageMagick.Formats;
using ImageOptimizer.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ImageOptimizer.Core.Tests;

[TestClass]
public sealed class CandidateVerifierTests
{
    [TestMethod]
    [DataRow(4001, 4000, true)]
    [DataRow(8000, 5000, true)]
    [DataRow(8001, 5000, false)]
    public void DimensionInspectionEnforcesRevisedPixelLimit(int width, int height, bool accepted)
    {
        byte[] source = Png16([0x12, 0x34, 0x56, 0x78, 0x9a, 0xbc, 0xff, 0xff]);
        byte[] header = source.AsSpan(16, 13).ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)height);
        using MemoryStream png = new();
        png.Write(source.AsSpan(0, 8));
        WriteChunk(png, "IHDR", header);
        png.Write(source.AsSpan(33));

        using MemoryStream webp = new();
        webp.Write("RIFF"u8);
        webp.Write(new byte[] { 18, 0, 0, 0 });
        webp.Write("WEBPVP8L"u8);
        webp.Write(new byte[] { 5, 0, 0, 0, 0x2f });
        Span<byte> dimensions = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(dimensions, (uint)(width - 1) | ((uint)(height - 1) << 14));
        webp.Write(dimensions);
        webp.WriteByte(0);

        Assert.AreEqual(accepted, CandidateVerifier.TryGetDimensions(png.ToArray(), ImageFormat.Png, out _, out _));
        Assert.AreEqual(accepted, CandidateVerifier.TryGetDimensions(webp.ToArray(), ImageFormat.WebP, out _, out _));
    }

    [TestMethod]
    public void SixteenBitTransparentRgbChangesAreRejected()
    {
        byte[] original = Png16([0x12, 0x34, 0x56, 0x78, 0x9a, 0xbc, 0x00, 0x00]);
        byte[] changed = Png16([0x12, 0x35, 0x56, 0x78, 0x9a, 0xbc, 0x00, 0x00]);
        AssertAccepted(original, original, ImageFormat.Png);
        AssertRejected(original, changed, ImageFormat.Png);
    }

    [TestMethod]
    public void PngMetadataAndBitDepthMustBeIdentical()
    {
        byte[] original = Png16([0x12, 0x34, 0x56, 0x78, 0x9a, 0xbc, 0xff, 0xff], "Comment\0one");
        byte[] changed = Png16([0x12, 0x34, 0x56, 0x78, 0x9a, 0xbc, 0xff, 0xff], "Comment\0two");
        AssertAccepted(original, original, ImageFormat.Png);
        AssertRejected(original, changed, ImageFormat.Png);
        Assert.IsFalse(CandidateVerifier.Verify(original, changed, ImageFormat.Png, MetadataPolicy.RemoveNonessential).Accepted);
    }

    [TestMethod]
    public void LossyVerificationAllowsColorChangesButRejectsAlphaAndMetadataChanges()
    {
        byte[] original = Png16([0x12, 0x34, 0x56, 0x78, 0x9a, 0xbc, 0x80, 0x00], "Comment\0same");
        byte[] color = Png16([0x22, 0x34, 0x56, 0x78, 0x9a, 0xbc, 0x80, 0x00], "Comment\0same");
        byte[] alpha = Png16([0x22, 0x34, 0x56, 0x78, 0x9a, 0xbc, 0x70, 0x00], "Comment\0same");
        byte[] metadata = Png16([0x22, 0x34, 0x56, 0x78, 0x9a, 0xbc, 0x80, 0x00], "Comment\0other");
        CandidateVerificationResult Verify(byte[] candidate) => CandidateVerifier.Verify(
            original, candidate, ImageFormat.Png, MetadataPolicy.Preserve, CancellationToken.None, OptimizationPreset.HighQuality);
        Assert.IsTrue(Verify(color).Accepted);
        Assert.IsFalse(Verify(alpha).Accepted);
        Assert.IsFalse(Verify(metadata).Accepted);
    }

    [TestMethod]
    public void LossyPngRejectsSignificantBitsMetadata()
    {
        byte[] source = Png16([0x12, 0x34, 0x56, 0x78, 0x9a, 0xbc, 0xff, 0xff]);
        using MemoryStream output = new();
        output.Write(source.AsSpan(0, 33));
        WriteChunk(output, "sBIT", [16, 16, 16, 16]);
        output.Write(source.AsSpan(33));
        byte[] image = output.ToArray();
        Assert.IsFalse(CandidateVerifier.Verify(image, image, ImageFormat.Png, MetadataPolicy.Preserve,
            CancellationToken.None, OptimizationPreset.HighQuality).Accepted);
    }

    [TestMethod]
    public void LossyPngAllowsStrippedSignificantBitsMetadata()
    {
        byte[] source = Png16([0x12, 0x34, 0x56, 0x78, 0x9a, 0xbc, 0xff, 0xff]);
        using MemoryStream output = new();
        output.Write(source.AsSpan(0, 33));
        WriteChunk(output, "sBIT", [16, 16, 16, 16]);
        output.Write(source.AsSpan(33));
        byte[] original = output.ToArray();
        byte[] stripped = MetadataRemoval.Remove(original, ImageFormat.Png, out _);

        Assert.IsTrue(CandidateVerifier.Verify(original, stripped, ImageFormat.Png, MetadataPolicy.RemoveNonessential,
            CancellationToken.None, OptimizationPreset.HighQuality).Accepted);
    }

    [TestMethod]
    public void EmbeddedColorProfileMustBePreserved()
    {
        using MagickImage image = new(MagickColors.Red, 8, 8);
        image.SetProfile(ColorProfiles.SRGB);
        byte[] profiled = image.ToByteArray(MagickFormat.Png);
        image.RemoveProfile("icc");
        byte[] withoutProfile = image.ToByteArray(MagickFormat.Png);
        AssertAccepted(profiled, profiled, ImageFormat.Png);
        AssertRejected(profiled, withoutProfile, ImageFormat.Png);
    }

    [TestMethod]
    public void ExcessiveCompressedMetadataIsRejectedBeforeDecode()
    {
        byte[] original = Png16([0x12, 0x34, 0x56, 0x78, 0x9a, 0xbc, 0xff, 0xff]);
        using MemoryStream payload = new();
        payload.Write("key\0\0"u8);
        using (ZLibStream compressor = new(payload, CompressionLevel.SmallestSize, true))
        {
            compressor.Write(new byte[4 * 1024 * 1024 + 1]);
        }

        using MemoryStream oversized = new();
        oversized.Write(original.AsSpan(0, 33));
        WriteChunk(oversized, "zTXt", payload.ToArray());
        oversized.Write(original.AsSpan(33));
        byte[] image = oversized.ToArray();
        AssertRejected(image, image, ImageFormat.Png);
    }

    [TestMethod]
    public void SamePngSamplesWithDifferentCompressionAreAccepted()
    {
        byte[] pixels = [0x12, 0x34, 0x56, 0x78, 0x9a, 0xbc, 0xff, 0xff];
        byte[] original = Png16(pixels, "Comment\0same", CompressionLevel.NoCompression);
        byte[] candidate = Png16(pixels, "Comment\0same", CompressionLevel.SmallestSize);
        Assert.IsFalse(original.AsSpan().SequenceEqual(candidate));
        AssertAccepted(original, candidate, ImageFormat.Png);
    }

    [TestMethod]
    public void JpegMetadataAndPixelsMustBeIdentical()
    {
        byte[] red = Jpeg(MagickColors.Red);
        byte[] blue = Jpeg(MagickColors.Blue);
        byte[] withComment = InsertJpegComment(red, "hello");
        byte[] changedComment = InsertJpegComment(red, "world");
        AssertAccepted(red, red, ImageFormat.Jpeg);
        AssertRejected(red, blue, ImageFormat.Jpeg);
        AssertAccepted(withComment, withComment, ImageFormat.Jpeg);
        AssertRejected(withComment, changedComment, ImageFormat.Jpeg);
    }

    [TestMethod]
    public void LosslessJpegCompressionIsAccepted()
    {
        using MagickImage image = new(MagickColors.Red, 128, 128);
        image.Quality = 80;
        byte[] original = image.ToByteArray(new JpegWriteDefines { OptimizeCoding = false });
        using MemoryStream stream = new();
        stream.Write(original);
        stream.Position = 0;
        new ImageMagick.ImageOptimizer().LosslessCompress(stream);
        byte[] candidate = stream.ToArray();
        Assert.IsTrue(candidate.Length < original.Length);
        AssertAccepted(original, candidate, ImageFormat.Jpeg);
    }

    [TestMethod]
    public void WebPRequiresLosslessPixelsIncludingHiddenRgb()
    {
        byte[] first = WebP(10);
        byte[] different = WebP(11);
        AssertAccepted(first, first, ImageFormat.WebP);
        AssertRejected(first, different, ImageFormat.WebP);
    }

    [TestMethod]
    public void DifferentlyCompressedLosslessWebPIsAccepted()
    {
        byte[] original = WebP(10, 0);
        byte[] candidate = WebP(10, 6);
        Assert.IsFalse(original.AsSpan().SequenceEqual(candidate));
        AssertAccepted(original, candidate, ImageFormat.WebP);
    }

    [TestMethod]
    public void LossyWebPCandidateIsRejected()
    {
        byte[] original = WebP(10);
        using MagickImage image = new(original, MagickFormat.WebP);
        image.Quality = 50;
        byte[] lossy = image.ToByteArray(MagickFormat.WebP);
        AssertRejected(original, lossy, ImageFormat.WebP);
    }

    [TestMethod]
    public void JpegExifOrientationMustBePreserved()
    {
        byte[] image = Jpeg(MagickColors.Red);
        byte[] rotated = InsertJpegExif(image, 6);
        byte[] normal = InsertJpegExif(image, 1);
        AssertAccepted(rotated, rotated, ImageFormat.Jpeg);
        AssertRejected(rotated, normal, ImageFormat.Jpeg);
    }

    [TestMethod]
    public void WebPEmbeddedXmpMustBePreserved()
    {
        byte[] image = WebP(10);
        byte[] original = AddWebPXmp(image, "<a>1</a>");
        byte[] changed = AddWebPXmp(image, "<a>2</a>");
        AssertAccepted(original, original, ImageFormat.WebP);
        AssertRejected(original, changed, ImageFormat.WebP);
    }

    [TestMethod]
    public void InvalidFormatAndCorruptPngAreRejected()
    {
        byte[] original = Png16([0x12, 0x34, 0x56, 0x78, 0x9a, 0xbc, 0xff, 0xff]);
        byte[] corrupt = (byte[])original.Clone();
        corrupt[^1] ^= 1;
        AssertRejected(original, corrupt, ImageFormat.Png);
        AssertRejected(original, original, ImageFormat.Jpeg);
    }

    [TestMethod]
    [DataRow("xqAG", false)]
    [DataRow("XqAg", false)]
    [DataRow("xqAg", true)]
    public void UnknownPngChunksMustBeAncillaryAndSafeToCopy(string type, bool accepted)
    {
        byte[] original = Png16([0x12, 0x34, 0x56, 0x78, 0x9a, 0xbc, 0xff, 0xff]);
        using MemoryStream output = new();
        output.Write(original.AsSpan(0, 33));
        WriteChunk(output, type, [1, 2, 3]);
        output.Write(original.AsSpan(33));
        byte[] image = output.ToArray();
        CandidateVerificationResult result = CandidateVerifier.Verify(image, image, ImageFormat.Png, MetadataPolicy.Preserve);
        Assert.AreEqual(accepted, result.Accepted, result.Detail);
    }

    private static void AssertAccepted(byte[] before, byte[] after, ImageFormat format)
    {
        CandidateVerificationResult result = CandidateVerifier.Verify(before, after, format, MetadataPolicy.Preserve);
        Assert.IsTrue(result.Accepted, result.Detail);
    }

    private static void AssertRejected(byte[] before, byte[] after, ImageFormat format)
    {
        CandidateVerificationResult result = CandidateVerifier.Verify(before, after, format, MetadataPolicy.Preserve);
        Assert.IsFalse(result.Accepted, result.Detail);
    }

    private static byte[] Png16(byte[] rgba, string? comment = null, CompressionLevel compression = CompressionLevel.Optimal)
    {
        using MemoryStream output = new();
        output.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        byte[] header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, 1);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), 1);
        header[8] = 16;
        header[9] = 6;
        WriteChunk(output, "IHDR", header);
        if (comment is not null)
        {
            WriteChunk(output, "tEXt", Encoding.ASCII.GetBytes(comment));
        }

        using MemoryStream compressed = new();
        using (ZLibStream zlib = new(compressed, compression, true))
        {
            zlib.WriteByte(0);
            zlib.Write(rgba);
        }

        WriteChunk(output, "IDAT", compressed.ToArray());
        WriteChunk(output, "IEND", []);
        return output.ToArray();
    }

    private static byte[] Jpeg(IMagickColor<ushort> color)
    {
        using MagickImage image = new(color, 8, 8);
        return image.ToByteArray(MagickFormat.Jpeg);
    }

    private static byte[] InsertJpegComment(byte[] jpeg, string comment)
    {
        byte[] text = Encoding.ASCII.GetBytes(comment);
        byte[] result = new byte[jpeg.Length + text.Length + 4];
        jpeg.AsSpan(0, 2).CopyTo(result);
        result[2] = 0xff;
        result[3] = 0xfe;
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(4), (ushort)(text.Length + 2));
        text.CopyTo(result, 6);
        jpeg.AsSpan(2).CopyTo(result.AsSpan(6 + text.Length));
        return result;
    }

    private static byte[] InsertJpegExif(byte[] jpeg, byte orientation)
    {
        byte[] exif =
        [
            0x45, 0x78, 0x69, 0x66, 0, 0, 0x49, 0x49, 0x2a, 0, 8, 0, 0, 0,
            1, 0, 0x12, 1, 3, 0, 1, 0, 0, 0, orientation, 0, 0, 0, 0, 0, 0, 0
        ];
        byte[] result = new byte[jpeg.Length + exif.Length + 4];
        jpeg.AsSpan(0, 2).CopyTo(result);
        result[2] = 0xff;
        result[3] = 0xe1;
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(4), (ushort)(exif.Length + 2));
        exif.CopyTo(result, 6);
        jpeg.AsSpan(2).CopyTo(result.AsSpan(6 + exif.Length));
        return result;
    }

    private static byte[] AddWebPXmp(byte[] image, string xmp)
    {
        byte[] text = Encoding.UTF8.GetBytes(xmp);
        using MemoryStream output = new();
        output.Write("RIFF"u8);
        output.Write(new byte[4]);
        output.Write("WEBP"u8);
        output.Write("VP8X"u8);
        output.Write(new byte[] { 10, 0, 0, 0, 0x14, 0, 0, 0, 1, 0, 0, 0, 0, 0 });
        output.Write(image.AsSpan(12));
        output.Write("XMP "u8);
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)text.Length);
        output.Write(size);
        output.Write(text);
        if ((text.Length & 1) != 0)
        {
            output.WriteByte(0);
        }

        byte[] result = output.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), (uint)result.Length - 8);
        return result;
    }

    private static byte[] WebP(byte hiddenRed, int method = 6)
    {
        using MagickImage image = new(MagickColors.Transparent, 2, 1);
        using (IPixelCollection<ushort> pixels = image.GetPixels())
        {
            pixels.SetPixel(0, 0, [(ushort)(hiddenRed * 257), 10000, 20000, 0]);
            pixels.SetPixel(1, 0, [10000, 20000, 30000, 65535]);
        }

        image.Quality = 100;
        return image.ToByteArray(new WebPWriteDefines { Lossless = true, Exact = true, Method = method });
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
