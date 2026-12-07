# Image optimization

A desktop tool for reducing image file size using lossless or opt-in lossy optimization.

## Language

**Original**:
The submitted image file, which remains untouched unless a **Verified candidate** is strictly smaller.
_Avoid_: Backup, source copy

**Lossless optimization**:
A reduction in encoded file size that preserves decoded pixels and transparency after applying the metadata policy. When metadata is preserved, display characteristics and animation playback are preserved too.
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
