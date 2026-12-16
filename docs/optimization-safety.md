# Optimization safety

This document states the requirements an optimization must meet before an original file is replaced, and describes the commit mechanism. "Must" sections are requirements. They are not claims that every format path already meets them; each path has to be shown to meet them by its own verification.

## Scope and pinned dependency

- Package: `Magick.NET-Q16-AnyCPU` 15.1.1. The Q16 build keeps up to 16 bits per channel. The package ships native payloads for Windows x64 and Windows arm64.
- Policy: an original is replaced only when the candidate is verified and smaller. Anything else leaves the original unchanged and reports a skipped or unverifiable result.

## JPEG: lossless versus Compress

Magick.NET's `JpegOptimizer` has two entry points with different guarantees:

- `LosslessCompress` is documented as lossless and does not overwrite the file unless the result is smaller.
- `Compress` is documented as sometimes decoding and re-encoding, "a small quality reduction". It must not be used where pixel-exact output is required.

Requirement: a mode promising no pixel change must use the lossless path only. The result must still be checked independently, not trusted from the method name.

For lossless JPEGs, both baseline and progressive encodings are attempted. Original application and comment segments from the JPEG header are restored before verification, because the encoder can change or combine them. Each smaller candidate must pass independent metadata, structure, display and pixel checks; unsupported segment placement or any verification failure leaves that candidate unused. Retained MPF secondary images remain byte-for-byte unchanged.

Byte-for-byte metadata checks cannot establish whether an unknown application segment contains references to absolute file offsets or other external data. Such proprietary metadata may need additional format-specific validation.

Sources: [JpegOptimizer.cs](https://raw.githubusercontent.com/dlemstra/Magick.NET/main/src/Magick.NET/ImageOptimizers/JpegOptimizer.cs), [ImageOptimizer.cs](https://raw.githubusercontent.com/dlemstra/Magick.NET/main/src/Magick.NET/ImageOptimizers/ImageOptimizer.cs), [PngOptimizer.cs](https://raw.githubusercontent.com/dlemstra/Magick.NET/main/src/Magick.NET/ImageOptimizers/PngOptimizer.cs).

## WebP

The built-in `ImageOptimizer` registers only JPEG, PNG, ICO and GIF optimizers (`CreateImageOptimizers`). It has no WebP optimizer, so WebP needs a separate encode through ImageMagick.

ImageMagick's [WebP reference](https://imagemagick.org/webp/) lists these options for a lossless attempt:

- `lossless=true` encodes without quality loss. Quality 100 or more also sets lossless, and `webp:lossless=false` can override that.
- `quality=100`.
- `exact=true` preserves RGB values under transparent pixels. It is off by default.
- `method=6`, the slowest and most thorough search (default 4).

These settings are intended to preserve hidden RGB data, but the output must be verified independently. A lossless candidate is accepted only if decoding it gives the same pixel data, including RGB under alpha 0, as decoding the original. Passing the settings is not proof. Lossy WebP explicitly uses `lossless=false`, quality 90 or 75, alpha quality 100, exact=true and method 6. Alpha samples are independently compared; lossy RGB, including hidden RGB, is not guaranteed identical.

## Lossy presets

High quality uses JPEG/WebP quality 90 and PNG quantization to at most 256 colors; Smaller files uses quality 75 and at most 128 PNG colors. These encoder parameters are not a guarantee of perceptual quality or savings. PNG quantization can visibly change images, especially gradients and text, and repeated lossy encoding can further degrade quality.

Lossy output is opt-in. The app requires confirmation before settings enter a combination of lossy encoding and replacement without a backup, and persists the confirmed setting. Saving as a new file preserves the original. For lossy candidates, verification checks structural validity, dimensions, color space, orientation, transparency samples and metadata but does not require matching RGB samples or establish a perceptual error bound. Lossy PNG may change bit depth or palette structure; JPEG sample precision and component identifiers remain checked. Candidates that cannot preserve the required semantics are skipped.

## Animation

APNG and animated WebP are processed as containers: each bounded frame image is optimized independently, then the original animation structure is rebuilt. Verification checks every decoded frame image and requires the canvas, frame rectangles, order, timing, loop count, disposal/blend controls, transparency, and background data to remain unchanged. APNG's separate default/fallback image is preserved and verified. Do not use the unavailable APNG collection delegate or generic animated-WebP collection writer.

Unknown or malformed container chunks, invalid controls, and inputs over the aggregate decoded-pixel budget are left unchanged with an explanatory result. Synchronous codec calls are not interruptible; cancellation is checked between frame processing and verification stages.

MPF JPEG optimization applies only to the primary JPEG. By default it rebuilds and verifies MPF offsets, lengths, image order, attributes, and dependencies; secondary images and intervening opaque bytes are copied unchanged and checked byte-for-byte.

The separately confirmed, default-off gain-map removal option applies only with JPEG metadata stripping. Switching to replacement does not repeat the gain-map confirmation; lossy replacement still requires its own confirmation. It recognizes a narrow two-image ISO 21496 gain-map layout with matching primary and secondary markers, supported metadata and a valid MPF index. It does not infer a role from a secondary index alone. After stripping metadata and removing the MPF index and secondary, the primary JPEG must pass independent verification. Other layouts or metadata policies retain secondary images and report that removal was skipped. This output is not a lossless preservation of the multi-image file even when primary pixels are unchanged. Originals of new-file outputs with an auxiliary image removed are excluded from automatic recycling, but remain eligible for explicitly confirmed manual recycling.

## Metadata

- Default: preserve all metadata, including ICC profile, EXIF, XMP and orientation.
- PNG and JPEG removal are configured independently; the previous shared setting migrates to both. WebP removal strips EXIF and XMP but retains ICC profiles and required container data.
- Removal strips PNG ancillary chunks other than transparency, and JPEG comments and application segments except JFIF and Adobe decoding markers. This includes ICC profiles, EXIF (including GPS and orientation), XMP, JPEG gain-map metadata, text and PNG DPI. Stripping may change HDR rendering, colors, orientation and other display properties.
- In animated PNG and WebP, metadata removal never removes animation controls or image relationships. Retained MPF secondary JPEGs, including their metadata, are intentionally untouched. The UI and documentation must not imply that stripping removes personal metadata from the entire multi-image file.
- Inputs without eligible records are left unchanged with an Unverifiable explanation; removal never silently behaves as preservation.
- Verification requires all supported removable records to be absent and retained records to match. For stripped images, decoded samples are compared against the stripped original, not its original display metadata. Lossy encoding may fall back to a smaller, metadata-only candidate.

Lossless PNG candidates use Magick.NET's lossless optimizer, then restore the retained non-IDAT chunks only when IHDR, palette and transparency records are unchanged. If that optimizer changes the PNG color type or bit depth, a second encode is attempted with the source color type and bit depth; it is still accepted only after chunk restoration and full candidate verification. Lossy PNG quantizes the image and first attempts the original structure; a palette candidate is allowed only when its required metadata can be safely restored. When preserving metadata, PNG files with hIST, sBIT or sPLT are skipped for lossy encoding, as are palette-changing candidates with bKGD. Verification checks CRCs and decoded samples as appropriate for the selected mode. Unknown PNG chunks must be ancillary and explicitly safe to copy; otherwise they are unverifiable. Unknown WebP chunks are skipped. Inputs are limited to 32 MiB, 40 million pixels per image, and 40 million aggregate decoded pixels across all frames/images; expanded compressed PNG metadata is capped at 4 MiB before native decoding. Larger images can require substantial memory because verification decodes both the original and the candidate.

The [PNG chunk naming rules](https://www.libpng.org/pub/png/spec/1.2/PNG-Structure.html#Chunk-naming-conventions) require editors not to copy unknown unsafe chunks after changing critical chunks, including IDAT. Retaining those records byte-for-byte would not establish their validity.

## Acceptance conditions

A candidate replaces the original only when all of these hold:

1. It decodes without error and has the same dimensions, color space, orientation and transparency semantics as the original after applying the metadata policy. Lossless output also preserves channel layout and bit depth.
2. Lossless pixel samples match that same reference exactly, including hidden RGB. Lossy output preserves alpha samples but may alter RGB and is not certified against a visual quality threshold.
3. Metadata policy above is satisfied.
4. The file is static, all multi-image relationships and animation controls are shown equal, or a separately requested and verified gain-map removal is performed.
5. The candidate is strictly smaller.
6. When replacing the original, it is unchanged since it was read, checked inside the transaction (next section). When saving a new file, the original is held against writes and renames while the snapshot is processed and the candidate published.

## Saving a new file

The optional new-file mode leaves the original untouched, including OneDrive cloud placeholders. A verified, strictly smaller candidate is staged in a private file in the same directory, flushed, and renamed by its held handle without replacing an existing path. Name collisions receive a numeric suffix. If publication fails or is cancelled before the rename, the temporary candidate is removed. New files retain the temporary file's owner-and-system-only access control rather than inheriting the directory's permissions.

After processing, a separate user-confirmed action can move eligible originals to the Recycle Bin. An opt-in setting can also recycle originals automatically after saving successful new-file results. Before each operation, the app checks the original and output against their saved file identities and SHA-256 digests and keeps the output locked against changes during recycling. It skips any result whose original path is also a result's output path. The Windows Shell recycles by path after the original's verification handle is closed, so a concurrent replacement can still be recycled instead. Windows can ask whether to permanently delete an item it cannot recycle; cancel that prompt to keep it.

## Commit mechanism: Transactional NTFS (TxF)

The commit is implemented on local Windows NTFS volumes with Kernel Transaction Manager transactions:

1. `CreateTransaction` creates a transaction.
2. `CreateFileTransactedW` opens the original with `GENERIC_READ | GENERIC_WRITE` and a share mode permitting reads.
3. Inside the transaction, compare the file's initial identity, last-write time and attributes, and its SHA-256, with the values recorded when the original was read.
4. Write the verified smaller candidate through the same transactional file handle.
5. Flush, check cancellation, then call `CommitTransaction`.
6. Closing the transaction handle without committing rolls the change back.

Regression tests run on real Windows and cover:

- Old bytes stay visible to outside readers until commit.
- Writes and renames by others fail while the transaction is active.
- Cancellation after staged writes rolls back.
- A replacement file with byte-identical content but a different identity is rejected.

There is no hash-then-rename fallback, because that leaves a gap between check and replace. If TxF is unavailable or unsupported, the original is left unchanged and the result is Unverifiable.

References: [CreateFileTransactedW](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-createfiletransactedw), [CommitTransaction](https://learn.microsoft.com/en-us/windows/win32/api/ktmw32/nf-ktmw32-committransaction).

## Limitation: TxF is discouraged for new applications

Microsoft [advises against TxF](https://learn.microsoft.com/en-us/windows/win32/fileio/deprecation-of-txf) for new applications. It says the APIs may be unavailable in future Windows versions and recommends alternatives. This is a conditional limitation, not universal support:

- Works only where TxF is present, on local NTFS.
- ReFS and SMB/network paths are unsupported; those files come back Unverifiable and unchanged.
- A future Windows release may remove TxF. The result for every file then becomes Unverifiable until the commit mechanism is replaced.

The product must show this to users (for example, an Unverifiable reason naming TxF/volume support), not hide it.

## Release validation limits

Tested: the regression tests above on the Windows environments actually used in development.

Not tested: Windows Server 2025 and native Windows ARM64 hardware. The arm64 native payload is shipped by the package, but running on real ARM64 has not been verified. Do not describe either as supported until a recorded test run exists.
