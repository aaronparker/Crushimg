# Crushimg

![Crushimg logo](img/appicon/crushimg48.png)

**Crushimg** (pronounced "crushing", "crush img" or "chrush image", or whatever floats your boat), is built to solve my own personal image optimisation workflows on Windows. Crushimg is inspired by [ImageOptim](https://imageoptim.com/mac) on macOS, which I use daily.

In building an app for Windows, I want to give it a first class UI while keeping the workflow as simple as possible. Additionally, Crushimg is intended to run on physical or virtual Windows, so it should behave itself in an enterprise environment too.

## About

Crushimg is a single-window, .NET 10 / WinUI 3 utility for lossless image optimization with Magick.NET. Optional lossy presets trade image fidelity for potentially smaller files.

Drop PNG/APNG, JPEG/MPO or WebP files into the app, choose **Open files**, use File Explorer's **Open with > Crushimg**, or select files and choose **Optimize with Crushimg** from the Windows 11 context menu. Processing starts immediately.

Each session result shows the file name, original and resulting size, saved bytes and percentage, and an explanatory status. Only a verified, strictly smaller candidate can be saved. By default it updates the same file without a permanent backup; optionally it is saved as a new file. Unsupported, unsafe and unverifiable cases leave the original intact; a savings result is not guaranteed.

The bottom activity line also shows the current run's total size reduction and average reduction per successful optimization when space permits. Repeated optimizations and saved copies each count; copies do not necessarily free disk space. Clearing results does not reset these statistics, but closing the app does.

Each result includes a file-format icon. Select a row and right-click (or press Shift+F10) to open the resulting image in its default viewer or show it selected in File Explorer.

![Crushimg main window](img/crushimg.png)

## Requirements and support

- Windows 11 (build 22000 or newer); x64 and ARM64 packages.
- Windows Server 2025 or newer requires **Desktop Experience**, MSIX deployment support and an interactive desktop. Server Core is not supported.
- The app bundles .NET and Windows App SDK runtimes; no separate ImageMagick installation is required.
- Replacing an original requires a writable **local NTFS** file with functioning Transactional NTFS (TxF). Saving a new file does not use TxF and can work with OneDrive cloud files; it requires permission to create files in the original folder. Linked files and other unverifiable cases are skipped.

Windows 11 x64 development execution, a native ARM64 packaged development launch, and Release builds for both architectures are verified. Full ARM64 scenario coverage, Server 2025 deployment, contrast themes and every supported Windows release still require testing on the corresponding machines. Microsoft's current [Windows App SDK support table](https://learn.microsoft.com/windows/apps/windows-app-sdk/support) does not explicitly list Server 2025; this repository does **not** claim vendor-certified Server 2025 support.

## Behavior

The Images, Watch, Settings and About views share one window.

![Crushimg main window](img/crushimg-settings.png)

**Optimization level** defaults to Lossless. The **High quality** and **Smaller files** presets are lossy:

- JPEG and WebP use quality 90 and 75, respectively.
- PNG is quantized to at most 256 or 128 colors.

PNG color reduction can visibly affect gradients and text. Re-encoding an already lossy image can degrade it further. Quality settings do not guarantee visual fidelity or a smaller result. Alpha samples and required metadata must still be preserved or the image is skipped. Some PNG structures cannot be safely quantized and are skipped.

Lossy replacement permanently changes the original without a backup. The app asks for confirmation before enabling the combination of lossy optimization and replacement, and remembers the confirmed setting. Saving as a new file retains the original unless automatic recycling is enabled.

By default, settings preserve metadata. PNG and JPEG metadata stripping are configured independently and can change colors or orientation. When upgrading from the previous shared setting, the app migrates that setting to both PNG and JPEG options. WebP metadata is always preserved.

To save a verified, smaller image beside the original instead of replacing it, enable new-file output. The filename template defaults to `{name}-optimized`: `{name}` is the original name without its extension, and the extension is retained automatically. Existing output names are never overwritten; a number is added instead.

The saved settings are captured when each file is submitted, so changing settings does not affect queued or active work. Results are not persisted.

After processing finishes, **Delete originals** offers to move originals of successful new-file results to the Recycle Bin. The confirmation lists the paths. Alternatively, enable **Automatically move originals to the Recycle Bin** in Output settings. Changed originals or optimized files are skipped. When a gain map was removed, the original is not automatically recycled but remains eligible for the confirmed manual action.

### Watch

**Watch** automatically optimizes new images added directly to selected folders while Crushimg is open. Add a folder with the folder picker or the Downloads and Screenshots shortcuts; it starts enabled, and its path and toggle choice are saved across restarts. The shortcuts use Windows' current known-folder locations and require the folders to exist and be accessible. Right-click a folder (or select it and press Shift+F10) to open it in File Explorer. Remove only removes the watch entry, never the folder or its files. Accessible local, removable-drive and network folders can be selected, subject to the optimizer's existing filesystem safety requirements.

Existing images, subfolders, edits, overwrites and images missed while monitoring is off are not processed. New copies, moves and completed temporary-file renames are eligible; generated Crushimg outputs are excluded to prevent loops. A file must become readable and stop changing for two seconds, within a two-minute readiness window, before optimization begins. A stalled arrival gets an explanatory failed result that can be retried from Images.

![Crushimg main window](img/crushimg-watch.png)

Automatic work shares the sequential queue with manual submissions and captures current settings on submission, **including replacement or recycling of originals when configured**. Watch shows each folder's monitoring status and queued/processing counts; detailed session results appear in Images. Disabling or removing a folder discards its pending automatic work but lets an already-running optimization finish. Unavailable folders remain listed and enabled and recover automatically. Monitoring gaps are reported visibly, and recovery starts fresh without catching up missed images.

### File Types

PNG/APNG stripping removes supported ancillary metadata including color profiles, DPI, text, EXIF and XMP, while retaining transparency and animation structure.

JPEG stripping removes supported comments and application metadata including EXIF, GPS, XMP, ICC profiles and gain-map metadata, while retaining markers needed for decoding and multi-image relationships. Secondary JPEG images and their embedded metadata remain unchanged unless gain-map removal is enabled: stripping does not promise complete removal of personal metadata from a multi-image file. Stripping can change HDR rendering, colors, orientation and other display properties.

Upgrades migrate a previously enabled shared metadata-removal setting to both the PNG/APNG and JPEG options.

Supported APNG and animated WebP files retain all frames, timing, looping, blend/disposal controls and any separate APNG still-image fallback. By default, MPF JPEG/MPO containers retain their image relationships and secondary images byte-for-byte; only the primary JPEG is optimized. The separately confirmed **Remove recognised JPEG gain maps** setting can remove an identified ISO gain map when JPEG metadata stripping is enabled. Switching to replacement does not repeat that confirmation. This may remove HDR information, including when the primary pixels are lossless. Unknown or unverifiable images are retained and the result explains when removal was skipped. These paths use the bundled codecs without an external FFmpeg installation.

Files with no eligible records when stripping is enabled, unfamiliar unsafe structures, and inputs above 32 MiB or 40 million pixels per image are left unchanged with an explanation. Multi-frame/multi-image files also have a 40-million-pixel aggregate budget across all frames and images, including fallback and secondary images. This conservative budget can exclude long or high-resolution animations; large images can still require substantial memory during optimization and verification.

Manually submitted duplicate paths are ignored while present in the list. **Clear completed** removes only finished results; queued and active entries stay visible. Clear a result before manually resubmitting its file.

Watch can accept a genuinely new image at a previously deleted path, but does not duplicate queued or active work. Folder traversal is not recursive.

Closing cancels queued files and waits for active work to reach a safe cancellation/commit boundary. Optionally, enable **Keep watching when closing the window** in Settings: clicking the title-bar close button minimizes the app instead when at least one watched folder is enabled, including when a folder is temporarily unavailable. The app keeps watching and processing while minimized. To exit, right-click Crushimg on the taskbar and choose **Close window**, or press Alt+F4; invoking the close button through UI automation also exits. With no enabled watched folders, closing exits normally. Window position, size and maximized state are restored on the next launch; placement is adjusted if the display configuration changes.

### Appearance

Appearance follows Windows light/dark/contrast settings. The window uses Mica with a transparent navigation content background when supported and the system background in high contrast or when Mica is unavailable.

Caption buttons follow the current app theme, using dark glyphs in light mode and light glyphs in dark mode. To check a running app's rendered caption colors, run `.\scripts\Test-CaptionColors.ps1 -AppPid <ProcessId> -Theme Light -ArtifactDirectory .\artifacts\caption-light` (or use `-Theme Dark` for an app already in dark mode). The check captures each caption button; it does not change Windows settings.

## Build and test

Install the .NET 10 SDK, Visual Studio Build Tools with **Desktop development with C++** (including the Windows 11 SDK 10.0.26100.0 and MSVC tools for the target architectures), and [WinApp CLI](https://github.com/microsoft/WinAppCli) 0.8 or newer. The native tools build the Explorer context-menu extension; the app itself uses ordinary .NET JIT builds. Developer Mode is needed for development registration.

For packaged development, use `winapp run` instead of launching the loose executable from a `bin` folder. For normal packaged use, install the signed MSIX bundle and launch **Crushimg** from Start or File Explorer's **Open with** menu. Unpackaged builds are published separately as described below.

```powershell
dotnet build .\src\Crushimg\Crushimg.csproj -p:Platform=x64
dotnet build .\src\Crushimg\Crushimg.csproj -p:Platform=ARM64 -r win-arm64
dotnet test .\tests\Crushimg.Core.Tests\Crushimg.Core.Tests.csproj
dotnet test .\tests\Crushimg.App.Tests\Crushimg.App.Tests.csproj
.\scripts\Test-ShellIcon.ps1 -ExtensionPath .\src\Crushimg\obj\ShellExtension\ARM64\Debug\Crushimg.ShellExtension.dll
winapp run .\src\Crushimg\Crushimg.csproj --arch x64 --devtools off --detach --json
```

Run the shell icon check with a DLL matching the architecture of the PowerShell process.

The `winapp run` command returns a process ID and AUMID for local UI checks. Run the following on an unlocked test desktop:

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

The script prints its output directory, which must not already exist. It contains `Crushimg-x64.msix`, `Crushimg-arm64.msix`, and the `unpackaged-x64` and `unpackaged-arm64` publish directories. Each unpackaged directory is self-contained; copy the entire directory and launch its `Crushimg.exe`, not the executable alone. The unsigned MSIX packages require separate signing and certificate trust before normal installation; see the next section.

Unpackaged settings remain stored separately from packaged settings in `%LOCALAPPDATA%\Crushimg\settings.json` so existing preferences are retained after the rename. Unpackaged builds do not register the MSIX-provided Explorer context menu or Open With associations. Test each architecture on an appropriate machine: x64 execution on ARM64 uses emulation and is not a substitute for native x64 testing.

## Direct MSIX distribution

Create a self-contained, unsigned two-architecture bundle:

```powershell
winapp package .\src\Crushimg\Crushimg.csproj --arch x64 --arch arm64 --no-sign --output .\artifacts\Crushimg.msixbundle
```

**Unsigned artifacts cannot be installed normally.** For local development:

1. Create a development-only certificate that matches the manifest publisher.
2. Explicitly approve trusting the certificate on the intended test machine. Administrator approval changes the machine trust store.
3. Package and install the development bundle.

```powershell
winapp cert generate --manifest .\src\Crushimg\Package.appxmanifest --output .\artifacts\devcert.pfx
# Administrator approval is required; this changes the machine trust store.
winapp cert install .\artifacts\devcert.pfx
winapp package .\src\Crushimg\Crushimg.csproj --arch x64 --arch arm64 --cert .\artifacts\devcert.pfx --output .\artifacts\Crushimg-dev.msixbundle
Add-AppxPackage .\artifacts\Crushimg-dev.msixbundle
```

The default certificate password is public and development-only. Never distribute it or commit certificates/passwords. No production credentials are generated or required to build.

For release, obtain a trusted code-signing certificate through your own signing policy, set `Identity.Publisher` in the package manifest to **exactly** its subject, rebuild the unsigned bundle, and sign using a protected pipeline. For example, with your approved certificate and timestamp service:

```powershell
winapp sign .\artifacts\Crushimg.msixbundle <protected-release-certificate.pfx> --timestamp <approved-timestamp-url>
```

Protect certificate passwords through your signing infrastructure rather than source or shell history. Release signing and certificate trust are user-owned deployment steps, not completed by this repository.

See [optimization safety](docs/optimization-safety.md) for verification boundaries and [domain vocabulary](GLOSSARY.md).
