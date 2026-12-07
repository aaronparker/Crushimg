# Animation and multi-image optimization

Status: ready-for-agent

## Confirmed scope

Support animated PNG (APNG), animated WebP, and structurally valid MPF JPEG
containers. Recognize `.apng` and `.mpo` alongside `.png`, `.jpg`, `.jpeg`,
and `.webp` in selection, drag/drop, and processing. Folders remain unsupported;
this feature does not introduce recursive folder discovery.
Validate content rather than trusting extensions. Preserve format and extension.

The supplied local example `C:\Temp\img\IMG_5420.jpeg` is an MPF JPEG with two
bounded JPEG images. The secondary image's purpose is unclassified; neither
its size nor its grayscale content establishes that it is a thumbnail,
gain map, depth image, or animation frame.

Do not upload the example or copy it into the repository. Use synthetic,
non-personal regression fixtures and validate the example locally.

## Preservation and implementation

Use existing codecs to optimize individual encoded images while preserving
the surrounding format structure. Do not add FFmpeg, another executable, or
an unrelated codec dependency. Do not rely on generic collection re-encoding:
the current APNG delegate is unavailable, and the animated WebP writer can
alter timing and compositing controls.

For APNG and animated WebP, preserve every frame, canvas and frame dimensions,
frame rectangles, frame order, durations, loop count, transparency, blend and
disposal controls, and required background information. Preserve an APNG
default/fallback image and whether it participates in the animation.

For MPF JPEG, optimize only the primary JPEG and preserve all secondary image
bytes unchanged, even under lossy presets or metadata stripping. Rebuild and
verify MPF image offsets, lengths, image order, attributes, and dependencies.
Do not interpret an unclassified secondary image as ordinary photographic
content or silently discard it.

Existing optimization presets and output settings continue to apply.
Lossless optimization preserves decoded pixels at the existing verifier's
precision for every image/frame. Lossy presets may change primary/frame
detail, but not animation controls or multi-image structure. Secondary MPF
images are always preserved byte-for-byte.

Only a verified candidate strictly smaller than the original is accepted.
Unknown, malformed, unverifiable, or over-budget structures remain unchanged
with a specific unsupported or verification explanation. A supported file
without a smaller verified candidate follows existing no-savings behaviour.

## Metadata policy

Strip metadata removes only supported descriptive metadata. Always retain
animation structure, multi-image relationships, and data required to
interpret auxiliary images, even when represented by metadata segments.

Opaque secondary JPEG bytes, including their embedded metadata, remain
unchanged. Explain this limitation in Metadata settings and documentation;
do not imply complete removal of personal metadata from the entire container.
No new settings controls are required.

## Resource and cancellation limits

Retain the 32 MiB input-file limit and 40-million-pixel per-image limit. Add a
40-million-pixel aggregate decoded budget covering all frames/images,
including separate APNG fallback images and MPF secondary images.

Exceeding the budget is explicitly unsupported and never modifies the original.
This is a conservative processing/verification budget, not a promise of a
particular peak memory footprint.

Preserve existing cancellation behaviour and check cancellation between
individual frame/image processing and verification stages. Do not claim that
synchronous native codec calls are interruptible.

## Acceptance criteria

- Valid multi-frame APNG and animated WebP can produce smaller verified files
  without flattening, changing playback controls, or losing fallback images.
- Cover APNG fallback images both inside and outside the animation, varying
  frame rectangles, timing, blend/disposal controls, and transparency.
- Cover animated WebP sub-10-ms delays, looping, blend/disposal controls,
  background colour, and mixed frame encoding where supported.
- MPF JPEG candidates preserve secondary bytes and valid index relationships.
- Verify the supplied MPF JPEG locally; do not report it unsupported merely
  because it contains an MPF index. No reduction is an acceptable result if
  no verified smaller candidate exists.
- Metadata preservation and stripping respect essential structure and disclose
  untouched secondary metadata.
- Malformed/truncated structures and over-budget inputs leave originals intact.
- `.apng` and `.mpo` work across all supported input routes and retain extensions.
- Existing still-image, overwrite, output-file, cancellation, and verification
  behaviour remains covered by focused regression tests.

## Format references

- [PNG Third Edition, including APNG](https://www.w3.org/TR/png-3/)
- [WebP container specification](https://developers.google.com/speed/webp/docs/riff_container)
- [Ultra HDR image format](https://developer.android.com/media/platform/hdr-image-format):
  explains why auxiliary JPEG images and associated interpretation data must
  not be treated as animation frames or disposable metadata.

## Design status

The user confirmed this design and authorized implementation in the current
checkout. No commits or pushes are authorized.
