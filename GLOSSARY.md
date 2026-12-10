# Image optimization

A desktop tool for reducing image file size using lossless or opt-in lossy optimization.

## Language

**Original**:
The submitted image file, which remains untouched unless a **Verified candidate** is strictly smaller.
_Avoid_: Backup, source copy

**Lossless optimization**:
A reduction in encoded file size that preserves decoded pixels and transparency after applying the metadata policy. **Animation** playback and **Multi-image file** relationships are always preserved; display characteristics are preserved when metadata is preserved.
_Avoid_: Visually lossless, quality reduction

**Lossy optimization**:
A reduction in encoded file size that may change decoded colors or visual details.
_Avoid_: Lossless

**Optimization preset**:
The selected level of image optimization, including whether changes to decoded colors are allowed.

**Candidate**:
A proposed replacement for an **Original**, not yet accepted as a **Verified candidate**.
_Avoid_: Optimized original

**Verified candidate**:
A **Candidate** whose safety checks satisfy the submission's **Optimization preset** and **Metadata policy**. Lossless candidates also preserve decoded pixels exactly; lossy candidates may change colors.
_Avoid_: Probably lossless

**Metadata policy**:
The choice to preserve metadata or strip supported PNG and JPEG metadata, potentially changing display characteristics or orientation.

**Submission**:
A file accepted for processing with the **Metadata policy** and **Optimization preset** in effect at that moment.
_Avoid_: Folder, batch setting

**Session result**:
A submission's status, original size, resulting size and savings, retained only until cleared or the window closes.
_Avoid_: History, saved report

**Run size reduction**:
The combined size reduction from successful optimizations during the current application run, including optimized copies whose originals remain. Repeated successful optimizations each contribute; this is not necessarily disk space freed.
_Avoid_: Disk space saved

**Watched folder**:
A folder selected for automatic optimization of **New arrivals**, with a saved enabled or disabled choice.
_Avoid_: Hot folder, monitored directory

**New arrival**:
An image newly added directly to a **Watched folder** while monitoring is active, rather than an existing image being edited or overwritten.
_Avoid_: File change, existing image

**Preferred priority**:
The user's saved choice of Normal or Low for Crushimg, retained even when an **Enforced priority** overrides it.
_Avoid_: Effective priority, administrator setting

**Enforced priority**:
The Normal or Low priority required by a valid administrator policy, taking precedence over the **Preferred priority**.
_Avoid_: User preference, effective priority

**Effective priority**:
The actual scheduling priority of the running Crushimg process, which can differ from the **Preferred priority** or **Enforced priority** when applying a change fails.
_Avoid_: Requested priority, selected priority

**Animation**:
An ordered sequence of image frames with playback timing, looping, and compositing behaviour, including any separate still-image fallback.
_Avoid_: Multi-image file

**Multi-image file**:
A single file containing multiple related images, which need not form an **Animation**.
_Avoid_: Animation, first-frame image

**Auxiliary image**:
An image accompanying a primary image in a **Multi-image file**, potentially supplying information needed to interpret or display the primary image.
_Avoid_: Thumbnail, animation frame

**Auxiliary-image removal**:
The opt-in removal of an identified **Auxiliary image** from a **Multi-image file**. This changes the file's image relationships even when the primary image's pixels are preserved.
