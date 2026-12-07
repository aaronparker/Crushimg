# Image Trim

![ImageTrim logo](img/appicon/imagetrim48.png)

A single-window, .NET 10 / WinUI 3 utility for image optimization with Magick.NET. Optimization is strictly lossless by default; optional lossy presets trade image fidelity for potentially smaller files. Drop PNG/APNG, JPEG/MPO or WebP files, choose **Open files**, use File Explorer's **Open with > Image Trim**, or select one or more files and choose **Optimize with Image Trim** from the Windows 11 context menu. Processing starts immediately and never changes the default image viewer. After installing or updating the app, restart File Explorer or sign out and back in if the menu entry is missing.

Each session result shows the file name, original and resulting size, saved bytes and percentage, and an explanatory status. Only a verified, strictly smaller candidate can be saved. By default it updates the same file without a permanent backup; optionally it is saved as a new file. Unsupported, unsafe and unverifiable cases leave the original intact; a savings result is not guaranteed.

The bottom activity line also shows the current run's total size reduction and average reduction per successful optimization when space permits. Repeated optimizations and saved copies each count; copies do not necessarily free disk space. Clearing results does not reset these statistics, but closing the app does.

Each result includes a file-format icon. Select a row and right-click (or press Shift+F10) to open the resulting image in its default viewer or show it selected in File Explorer.

![Image Trim main window](img/imagetrim.png)

## Requirements and support

- Windows 11 (build 22000 or newer); x64 and ARM64 packages.
- Windows Server 2025 or newer requires **Desktop Experience**, MSIX deployment support and an interactive desktop. Server Core is not supported.
- The app bundles .NET and Windows App SDK runtimes; no separate ImageMagick installation is required.
- Replacing an original requires a writable **local NTFS** file with functioning Transactional NTFS (TxF). Saving a new file does not use TxF and can work with OneDrive cloud files; it requires permission to create files in the original folder. Linked files and other unverifiable cases are skipped.

Windows 11 x64 development execution, a native ARM64 packaged development launch, and Release builds for both architectures are verified. Full ARM64 scenario coverage, Server 2025 deployment, contrast themes and every supported Windows release still require testing on the corresponding machines. Microsoft's current [Windows App SDK support table](https://learn.microsoft.com/windows/apps/windows-app-sdk/support) does not explicitly list Server 2025; this repository does **not** claim vendor-certified Server 2025 support.

## Behavior

The Images, Watch, Settings and About views share one window. Settings preserve metadata by default; independent PNG and JPEG stripping options can change colors or orientation. The previous shared setting applies to both formats when upgrading. WebP metadata is always preserved. Optionally save a verified, smaller image as a new file beside the original instead of replacing it. The filename template defaults to `{name}-optimized`: `{name}` is the original name without its extension, which is retained automatically. Existing output names are never overwritten; a number is added instead. The saved settings are captured when each file is submitted, so changing them does not affect queued or active work. Results are not persisted.

![Image Trim main window](img/imagetrim-settings.png)

**Optimization level** defaults to Lossless. High quality and Smaller files are lossy: respectively, JPEG and WebP use quality 90 or 75, while PNG is quantized to at most 256 or 128 colors. PNG color reduction can visibly affect gradients and text; re-encoding an already lossy image can degrade it further. Quality settings do not guarantee visual fidelity or a smaller result. Alpha samples and required metadata must still be preserved or the image is skipped. Some PNG structures cannot be safely quantized and are skipped.

Lossy replacement permanently changes the original without a backup. The app asks for confirmation before enabling the combination of lossy optimization and replacement, and remembers the confirmed setting. Saving as a new file retains the original unless automatic recycling is enabled.

After processing finishes, **Delete originals** offers to move originals of successful new-file results to the Recycle Bin. The confirmation lists the paths. Alternatively, enable **Automatically move originals to the Recycle Bin** in Output settings; it is off by default and applies to newly submitted files saved as new files. Changed originals or optimized files are skipped. Windows recycling is path-based, so another process can still replace an original after the check. If Windows warns that an item cannot be recycled, cancel the operation.

The dismissible message banner appears on Images, Watch and Settings. Switching tabs keeps the current message, and new errors can reopen the banner after dismissal.

The Watch output notice appears above the toolbar until dismissed. Its dismissal is saved across app restarts.

**Watch** automatically optimizes new images added directly to selected folders while Image Trim is open. Add a folder with the folder picker; it starts enabled, and its path and toggle choice are saved across restarts. Right-click a folder (or select it and press Shift+F10) to open it in File Explorer. Remove only removes the watch entry, never the folder or its files. Accessible local, removable-drive and network folders can be selected, subject to the optimizer's existing filesystem safety requirements.

Existing images, subfolders, edits, overwrites and images missed while monitoring is off are not processed. New copies, moves and completed temporary-file renames are eligible; generated Image Trim outputs are excluded to prevent loops. A file must become readable and stop changing for two seconds, within a two-minute readiness window, before optimization begins. A stalled arrival gets an explanatory failed result that can be retried from Images.

Automatic work shares the sequential queue with manual submissions and captures current settings on submission, **including replacement or recycling of originals when configured**. Watch shows each folder's monitoring status and queued/processing counts; detailed session results appear in Images. Disabling or removing a folder discards its pending automatic work but lets an already-running optimization finish. Unavailable folders remain listed and enabled and recover automatically. Monitoring gaps are reported visibly, and recovery starts fresh without catching up missed images.

PNG/APNG stripping removes supported ancillary metadata including color profiles, DPI, text, EXIF and XMP, while retaining transparency and animation structure. JPEG stripping removes supported comments and application metadata including EXIF, GPS, XMP and ICC profiles, retaining markers needed for decoding, multi-image relationships and auxiliary-image interpretation. Secondary JPEG images and their embedded metadata remain unchanged: stripping does not promise complete removal of personal metadata from a multi-image file. Stripping can change colors, orientation and other display properties. Previously enabled metadata removal settings now use this broader policy.

Supported APNG and animated WebP files retain all frames, timing, looping, blend/disposal controls and any separate APNG still-image fallback. MPF JPEG/MPO containers retain their image relationships and secondary images byte-for-byte; only the primary JPEG is optimized, including under lossy presets. These paths use the bundled codecs without an external FFmpeg installation. Unsupported or unverifiable variants remain unchanged rather than being flattened to a single image.

Files with no eligible records when stripping is enabled, unfamiliar unsafe structures, and inputs above 32 MiB or 40 million pixels per image are left unchanged with an explanation. Multi-frame/multi-image files also have a 40-million-pixel aggregate budget across all frames and images, including fallback and secondary images. This conservative budget can exclude long or high-resolution animations; large images can still require substantial memory during optimization and verification.

Manually submitted duplicate paths are ignored while present in the list. **Clear completed** removes only finished results; queued and active entries stay visible. Clear a result before manually resubmitting its file. Watch can accept a genuinely new image at a previously deleted path, but does not duplicate queued or active work. Folder traversal is not recursive. Closing cancels queued files and waits for active work to reach a safe cancellation/commit boundary. Window position, size and maximized state are restored on the next launch; placement is adjusted if the display configuration changes.

Appearance follows Windows light/dark/contrast settings. The window uses Mica with a transparent navigation content background when supported and the system background in high contrast or when Mica is unavailable.

Caption buttons follow the current app theme, using dark glyphs in light mode and light glyphs in dark mode. To check a running app's rendered caption colors, run `.\scripts\Test-CaptionColors.ps1 -AppPid <ProcessId> -Theme Light -ArtifactDirectory .\artifacts\caption-light` (or use `-Theme Dark` for an app already in dark mode). The check captures each caption button; it does not change Windows settings.

## Build and test

Install the .NET 10 SDK, Visual Studio Build Tools with **Desktop development with C++** (including the Windows 11 SDK 10.0.26100.0 and MSVC tools for the target architectures), and [WinApp CLI](https://github.com/microsoft/WinAppCli) 0.8 or newer. The native tools build the Explorer context-menu extension; the app itself uses ordinary .NET JIT builds. Developer Mode is needed for development registration.

For packaged development, use `winapp run` instead of launching the loose executable from a `bin` folder. For normal packaged use, install the signed MSIX bundle and launch **Image Trim** from Start or File Explorer's **Open with** menu. Unpackaged builds are published separately as described below.

```powershell
dotnet build .\src\ImageOptimizer\ImageOptimizer.csproj -p:Platform=x64
dotnet build .\src\ImageOptimizer\ImageOptimizer.csproj -p:Platform=ARM64 -r win-arm64
dotnet test .\tests\ImageOptimizer.Core.Tests\ImageOptimizer.Core.Tests.csproj
dotnet test .\tests\ImageOptimizer.App.Tests\ImageOptimizer.App.Tests.csproj
.\scripts\Test-ShellIcon.ps1 -ExtensionPath .\src\ImageOptimizer\obj\ShellExtension\ARM64\Debug\ImageOptimizer.ShellExtension.dll
winapp run .\src\ImageOptimizer\ImageOptimizer.csproj --arch x64 --devtools off --detach --json
```

Run the shell icon check with a DLL matching the architecture of the PowerShell process.

Use the returned process ID and AUMID for the local UI checks, on an unlocked test desktop:

```powershell
.\scripts\Test-Ui.ps1 -AppPid <ProcessId> -Aumid '<AUMID>' -ArtifactDirectory .\artifacts\ui
```

The UI script exercises real navigation, settings and lossy-replacement confirmation, successful lossless PNG optimization through the file picker, file selection and context actions, missing-file errors, Open With activation, duplicate suppression, clearing and accessible names. It opens File Explorer and the default image viewer, so run it on a test desktop. Its generated, deliberately uncompressed fixture is not a representative savings benchmark. Inspect its JSON report and screenshots. Manual release checks must also cover drag/drop from Explorer, keyboard-only navigation, narrow windows, Windows light/dark/contrast transitions, closing during a large native optimization, native ARM64 and Server 2025 Desktop Experience.

### Four test variants

Build separate Release outputs for both architectures:

```powershell
.\scripts\Build-TestVariants.ps1
# Or choose a new output directory:
.\scripts\Build-TestVariants.ps1 -OutputDirectory .\artifacts\my-test-variants
```

The script prints its output directory, which must not already exist. It contains `ImageTrim-x64.msix`, `ImageTrim-arm64.msix`, and the `unpackaged-x64` and `unpackaged-arm64` publish directories. Each unpackaged directory is self-contained; copy the entire directory and launch its `ImageOptimizer.exe`, not the executable alone. The unsigned MSIX packages require separate signing and certificate trust before normal installation; see the next section.

Unpackaged settings are stored separately from packaged settings in `%LOCALAPPDATA%\Image Trim\settings.json`. Unpackaged builds do not register the MSIX-provided Explorer context menu or Open With associations. Test each architecture on an appropriate machine: x64 execution on ARM64 uses emulation and is not a substitute for native x64 testing.

## Direct MSIX distribution

Create a self-contained, unsigned two-architecture bundle:

```powershell
winapp package .\src\ImageOptimizer\ImageOptimizer.csproj --arch x64 --arch arm64 --no-sign --output .\artifacts\ImageOptimizer.msixbundle
```

**Unsigned artifacts cannot be installed normally.** For local development, create a development-only certificate that matches the manifest publisher, then explicitly approve trusting it on the intended test machine:

```powershell
winapp cert generate --manifest .\src\ImageOptimizer\Package.appxmanifest --output .\artifacts\devcert.pfx
# Administrator approval is required; this changes the machine trust store.
winapp cert install .\artifacts\devcert.pfx
winapp package .\src\ImageOptimizer\ImageOptimizer.csproj --arch x64 --arch arm64 --cert .\artifacts\devcert.pfx --output .\artifacts\ImageOptimizer-dev.msixbundle
Add-AppxPackage .\artifacts\ImageOptimizer-dev.msixbundle
```

The default certificate password is public and development-only. Never distribute it or commit certificates/passwords. No production credentials are generated or required to build.

For release, obtain a trusted code-signing certificate through your own signing policy, set `Identity.Publisher` in the package manifest to **exactly** its subject, rebuild the unsigned bundle, and sign using a protected pipeline. For example, with your approved certificate and timestamp service:

```powershell
winapp sign .\artifacts\ImageOptimizer.msixbundle <protected-release-certificate.pfx> --timestamp <approved-timestamp-url>
```

Protect certificate passwords through your signing infrastructure rather than source or shell history. Release signing and certificate trust are user-owned deployment steps, not completed by this repository.

See [optimization safety](docs/optimization-safety.md) for verification boundaries and [domain vocabulary](GLOSSARY.md).
