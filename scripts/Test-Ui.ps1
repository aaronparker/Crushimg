param(
    [Parameter(Mandatory)][int]$AppPid,
    [Parameter(Mandatory)][string]$Aumid,
    [Parameter(Mandatory)][string]$ArtifactDirectory
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$previousWorkflow = $env:WINAPP_UI_WORKFLOW_ID
$env:WINAPP_UI_WORKFLOW_ID = [guid]::NewGuid().ToString('N')
$results = [Collections.Generic.List[object]]::new()
$screenshots = [Collections.Generic.List[string]]::new()
$ArtifactDirectory = [IO.Path]::GetFullPath($ArtifactDirectory)
New-Item -ItemType Directory -Force -Path $ArtifactDirectory | Out-Null

function Invoke-Checked {
    param([string[]]$Arguments)
    $output = @(& winapp @Arguments)
    if ($LASTEXITCODE -ne 0) { throw "winapp failed: $($Arguments -join ' '): $($output -join "`n")" }
    $output
}

function Invoke-Ui {
    param([string[]]$Arguments, [string]$Window)
    $selector = if ($Window) { @('-w', $Window) } else { @('-a', "$AppPid") }
    Invoke-Checked (@('ui') + $Arguments + $selector)
}

function Test-Ui {
    param([string]$Name, [scriptblock]$Body)
    try {
        & $Body | Out-Null
        $results.Add(@{ name = $Name; status = 'PASS' })
    } catch {
        $results.Add(@{ name = $Name; status = 'FAIL'; detail = "$_" })
    }
}

function Save-Screenshot {
    param([string]$Name)
    $file = Join-Path $ArtifactDirectory $Name
    Invoke-Ui @('screenshot', '--output', $file) -Window $script:hwnd | Out-Null
    if (-not (Test-Path -LiteralPath $file) -or (Get-Item -LiteralPath $file).Length -eq 0) {
        throw "Screenshot missing: $file"
    }
    $screenshots.Add($file)
}

function Get-ResultCount {
    $tree = Invoke-Ui @('inspect', 'FileResults', '--depth', '8', '--json') | ConvertFrom-Json
    function Get-Nodes($nodes) {
        foreach ($node in $nodes) {
            $node
            Get-Nodes $node.children
        }
    }
    @(Get-Nodes @($tree.windows | ForEach-Object { $_.elements }) |
        Where-Object { $_.type -eq 'ListItem' }).Count
}

try {
    $windows = @(Invoke-Ui @('list-windows', '--json') | ConvertFrom-Json)
    $main = $windows | Where-Object { $_.className -eq 'WinUIDesktopWin32WindowClass' } | Select-Object -First 1
    if (-not $main) { throw 'No real application window; UI tests cannot pass.' }
    if ($main.title -ne 'Crushimg') { throw "Unexpected window title: $($main.title)" }
    $script:hwnd = [string]$main.hwnd
    $fixture = Join-Path $ArtifactDirectory 'ui-fixture.png'
    Add-Type -TypeDefinition @'
using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;
public static class ImageOptimizerUiFixture
{
    public static void Create(string path)
    {
        using FileStream file = File.Create(path);
        file.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        byte[] header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0, 4), 64);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4, 4), 64);
        header[8] = 8;
        header[9] = 6;
        Chunk(file, "IHDR", header);
        using MemoryStream data = new MemoryStream();
        using (ZLibStream compressor = new ZLibStream(data, CompressionLevel.NoCompression, true))
        {
            for (int y = 0; y < 64; y++)
            {
                compressor.WriteByte(0);
                for (int x = 0; x < 64; x++)
                    compressor.Write(new byte[] { (byte)(x * 4), (byte)(y * 4), (byte)((x + y) * 2), (byte)(x * 4) });
            }
        }
        Chunk(file, "IDAT", data.ToArray());
        Chunk(file, "IEND", Array.Empty<byte>());
    }
    private static void Chunk(Stream file, string name, byte[] payload)
    {
        byte[] number = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(number, (uint)payload.Length);
        file.Write(number);
        byte[] type = Encoding.ASCII.GetBytes(name);
        file.Write(type);
        file.Write(payload);
        uint crc = 0xffffffff;
        foreach (byte value in type) crc = Update(crc, value);
        foreach (byte value in payload) crc = Update(crc, value);
        BinaryPrimitives.WriteUInt32BigEndian(number, ~crc);
        file.Write(number);
    }
    private static uint Update(uint crc, byte value)
    {
        crc ^= value;
        for (int bit = 0; bit < 8; bit++)
            crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
        return crc;
    }
}
'@
    [ImageOptimizerUiFixture]::Create($fixture)
    $originalLength = (Get-Item -LiteralPath $fixture).Length

    Test-Ui 'Images page and empty state' {
        Invoke-Ui @('invoke', 'FilesNavigation')
        Invoke-Ui @('wait-for', 'OpenFiles', '-t', '3000')
        if ((Get-ResultCount) -ne 0) { throw 'Expected no session results.' }
        $tree = Invoke-Ui @('inspect', '--depth', '8', '--json') | Out-String
        foreach ($label in @('Drop PNG, JPEG or WebP')) {
            if (-not $tree.Contains($label)) { throw "Missing empty-state content: $label" }
        }
        foreach ($label in @('Optimize images', 'Smaller files. The same image.', 'Your session results will appear here.', 'Results are kept only for this session', 'Replaces the same file only')) {
            if ($tree.Contains($label)) { throw "Unexpected content on Images: $label" }
        }
        Save-Screenshot '01-images.png'
    }
    Test-Ui 'Settings contains application and safety details' {
        Invoke-Ui @('invoke', 'SettingsItem')
        $tree = Invoke-Ui @('inspect', '--depth', '12', '--json') | Out-String
        foreach ($label in @('About', 'Crushimg', 'WinUI 3', '.NET 10', 'Magick.NET', 'Version 1.0.2-alpha', 'Saves only verified, strictly smaller images')) {
            if (-not $tree.Contains($label)) { throw "Missing About detail: $label" }
        }
        if ($tree.Contains('AboutNavigation')) { throw 'The separate About navigation item is still present.' }
        Save-Screenshot '03-settings-about.png'
    }
    Test-Ui 'Settings cards are centered and clear of the scrollbar' {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class ImageOptimizerUiWindow
{
    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
'@
        $window = @(Invoke-Ui @('list-windows', '--json') | ConvertFrom-Json) |
            Where-Object { [string]$_.hwnd -eq $script:hwnd } | Select-Object -First 1
        $inspection = Invoke-Ui @('inspect', '--json') | ConvertFrom-Json
        $scale = [double]$inspection.windows[0].scale
        if (-not $window -or $scale -le 0) { throw 'Unable to determine window size and DPI.' }
        try {
            $width = [int](1100 * $scale)
            if (-not [ImageOptimizerUiWindow]::SetWindowPos([IntPtr]::new([long]$script:hwnd), [IntPtr]::Zero, 0, 0, $width, $window.height, 0x16)) {
                throw 'Unable to resize the window.'
            }
            Invoke-Ui @('invoke', 'SettingsItem')
            $panel = (Invoke-Ui @('get-property', 'SettingsPanel', '--json') | ConvertFrom-Json).element
            $card = (Invoke-Ui @('get-property', 'AppThemeSection', '--json') | ConvertFrom-Json).element
            if (-not $panel -or -not $card -or $panel.width -le 0 -or $card.width -le 0) {
                throw 'Settings layout bounds are unavailable.'
            }
            $left = $card.x - $panel.x
            $right = $panel.x + $panel.width - $card.x - $card.width
            if ([Math]::Abs($left - $right) -gt 2 * $scale -or $right -lt 11 * $scale) {
                throw "Settings card margins are unbalanced or too narrow: left=$left, right=$right."
            }
        } finally {
            if (-not [ImageOptimizerUiWindow]::SetWindowPos([IntPtr]::new([long]$script:hwnd), [IntPtr]::Zero, 0, 0, $window.width, $window.height, 0x16)) {
                throw 'Unable to restore the window size.'
            }
        }
    }
    Test-Ui 'Settings in the same window and default metadata preservation' {
        Invoke-Ui @('invoke', 'SettingsItem')
        Invoke-Ui @('invoke', 'MetadataSection', '--action', 'expand')
        Invoke-Ui @('wait-for', 'PngMetadataToggle', '--value', 'Off', '-t', '3000')
        Invoke-Ui @('wait-for', 'JpegMetadataToggle', '--value', 'Off', '-t', '3000')
        Invoke-Ui @('invoke', 'PngMetadataToggle', '--action', 'toggle-on')
        Invoke-Ui @('wait-for', 'PngMetadataToggle', '--value', 'On', '-t', '3000')
        Invoke-Ui @('wait-for', 'JpegMetadataToggle', '--value', 'Off', '-t', '3000')
        $tree = Invoke-Ui @('inspect', '--depth', '8', '--json') | Out-String
        if ($tree.Contains('Appearance follows Windows light')) { throw 'Appearance information is still on Settings.' }
        if ($tree.Contains('This setting is saved for')) { throw 'Settings timing information is still on Settings.' }
        Invoke-Ui @('invoke', 'FilesNavigation')
        Invoke-Ui @('invoke', 'SettingsItem')
        Invoke-Ui @('wait-for', 'PngMetadataToggle', '--value', 'On', '-t', '3000')
        Invoke-Ui @('invoke', 'JpegMetadataToggle', '--action', 'toggle-on')
        Invoke-Ui @('wait-for', 'JpegMetadataToggle', '--value', 'On', '-t', '3000')
        Invoke-Ui @('invoke', 'PngMetadataToggle', '--action', 'toggle-off')
        Invoke-Ui @('wait-for', 'JpegMetadataToggle', '--value', 'On', '-t', '3000')
        Invoke-Ui @('invoke', 'JpegMetadataToggle', '--action', 'toggle-off')
        Save-Screenshot '02-settings.png'
    }
    Test-Ui 'Lossy replacement requires confirmation in either order' {
        Invoke-Ui @('invoke', 'OptimizationSection', '--action', 'expand')
        Invoke-Ui @('invoke', 'OutputSection', '--action', 'expand')
        Invoke-Ui @('invoke', 'PresetLossless', '--action', 'select')
        Invoke-Ui @('invoke', 'SaveAsNewToggle', '--action', 'toggle-off')
        Invoke-Ui @('invoke', 'PresetHighQuality', '--action', 'select')
        Invoke-Ui @('wait-for', 'PrimaryButton', '-t', '3000')
        Invoke-Ui @('invoke', 'CloseButton', '--type', 'Button')
        Invoke-Ui @('wait-for', 'PresetLossless', '-p', 'IsSelected', '--value', 'True', '-t', '3000')
        $lossless = Invoke-Ui @('get-property', 'PresetLossless', '--json') | ConvertFrom-Json
        if ($lossless.properties.IsSelected -ne 'True') { throw 'Cancel did not retain the lossless preset.' }

        Invoke-Ui @('invoke', 'SaveAsNewToggle', '--action', 'toggle-on')
        Invoke-Ui @('invoke', 'PresetHighQuality', '--action', 'select')
        Invoke-Ui @('invoke', 'SaveAsNewToggle', '--action', 'toggle')
        Invoke-Ui @('wait-for', 'PrimaryButton', '-t', '3000')
        Invoke-Ui @('invoke', 'CloseButton', '--type', 'Button')
        Invoke-Ui @('wait-for', 'SaveAsNewToggle', '--value', 'On', '-t', '3000')
        Invoke-Ui @('invoke', 'PresetLossless', '--action', 'select')
        Invoke-Ui @('invoke', 'SaveAsNewToggle', '--action', 'toggle-off')
        Invoke-Ui @('invoke', 'OptimizationSection', '--action', 'collapse')
        Invoke-Ui @('invoke', 'OptimizationSection', '--action', 'expand')
        Invoke-Ui @('wait-for', 'PresetLossless', '-p', 'IsSelected', '--value', 'True', '-t', '3000')
    }
    Test-Ui 'Gain-map removal confirmation appears only when enabled' {
        Invoke-Ui @('invoke', 'Metadata', '--type', 'Button', '--action', 'expand')
        Invoke-Ui @('scroll-into-view', 'AuxiliaryRemovalToggle')
        Invoke-Ui @('wait-for', 'AuxiliaryRemovalToggle', '-p', 'ToggleState', '--value', 'Off', '-t', '3000')
        Invoke-Ui @('invoke', 'AuxiliaryRemovalToggle', '--action', 'toggle')
        Invoke-Ui @('wait-for', 'PrimaryButton', '-t', '3000')
        Invoke-Ui @('invoke', 'CloseButton', '--type', 'Button')
        Invoke-Ui @('wait-for', 'AuxiliaryRemovalToggle', '-p', 'ToggleState', '--value', 'Off', '-t', '3000')
        Invoke-Ui @('invoke', 'AuxiliaryRemovalToggle', '--action', 'toggle')
        Invoke-Ui @('wait-for', 'PrimaryButton', '-t', '3000')
        Invoke-Ui @('invoke', 'PrimaryButton')
        Start-Sleep -Seconds 2
        $tree = Invoke-Ui @('inspect', '--interactive', '--json') | ConvertFrom-Json
        function Get-DialogNodes($nodes) {
            foreach ($node in $nodes) {
                if ($node) { $node; Get-DialogNodes $node.children }
            }
        }
        $nodes = @(Get-DialogNodes @($tree.windows | ForEach-Object { $_.elements }))
        if (@($nodes | Where-Object { $_.automationId -eq 'PrimaryButton' -and $_.name -eq 'Allow removal' }).Count) {
            throw 'Gain-map confirmation appeared again after accepting it.'
        }
        Invoke-Ui @('wait-for', 'AuxiliaryRemovalToggle', '-p', 'ToggleState', '--value', 'On', '-t', '3000')
        Invoke-Ui @('invoke', 'SaveAsNewToggle', '--action', 'toggle-on')
        Invoke-Ui @('scroll-into-view', 'SaveAsNewToggle')
        Invoke-Ui @('click', 'SaveAsNewToggle')
        Invoke-Ui @('wait-for', 'SaveAsNewToggle', '-p', 'ToggleState', '--value', 'Off', '-t', '3000')
        Start-Sleep -Seconds 2
        $tree = Invoke-Ui @('inspect', '--interactive', '--json') | ConvertFrom-Json
        $nodes = @(Get-DialogNodes @($tree.windows | ForEach-Object { $_.elements }))
        if (@($nodes | Where-Object { $_.automationId -eq 'PrimaryButton' -and $_.name -eq 'Allow removal' }).Count) {
            throw 'Switching to replacement unexpectedly requested gain-map confirmation.'
        }
        Invoke-Ui @('invoke', 'AuxiliaryRemovalToggle', '--action', 'toggle-off')
    }
    Test-Ui 'Picker submits immediately and reports sizes' {
        Invoke-Ui @('invoke', 'FilesNavigation')
        Invoke-Ui @('invoke', 'OpenFiles')
        $picker = $null
        $deadline = [DateTime]::UtcNow.AddSeconds(5)
        do {
            $picker = @(Invoke-Checked @('ui', 'list-windows', '--json') | ConvertFrom-Json) |
                Where-Object { [string]$_.ownerHwnd -eq $script:hwnd -and $_.className -eq '#32770' } |
                Select-Object -First 1
            if (-not $picker) { Start-Sleep -Milliseconds 100 }
        } until ($picker -or [DateTime]::UtcNow -gt $deadline)
        if (-not $picker) { throw 'No owned Open picker.' }
        Invoke-Ui @('set-value', '1148', $fixture, '--type', 'Edit') -Window $picker.hwnd
        Invoke-Ui @('invoke', '1', '--type', 'Button') -Window $picker.hwnd
        Invoke-Ui @('wait-for', 'ui-fixture.png', '--type', 'Text', '-t', '30000')
        Invoke-Ui @('wait-for', 'Activity', '--value', 'Ready.', '--contains', '-t', '30000')
        if ((Get-ResultCount) -ne 1) { throw 'Expected exactly one completed result.' }
        $tree = Invoke-Ui @('inspect', 'FileResults', '--depth', '8', '--json') | Out-String
        foreach ($label in @('Original size', 'Resulting size', 'Saved', 'bytes')) {
            if (-not $tree.Contains($label)) { throw "Missing result data: $label" }
        }
        if (-not $tree.Contains('Optimized') -or (Get-Item -LiteralPath $fixture).Length -ge $originalLength) {
            throw 'The verified PNG was not optimized to a smaller file.'
        }
        Save-Screenshot '04-result.png'
    }
    Test-Ui 'File rows are selectable and expose mouse and keyboard context actions' {
        Invoke-Ui @('click', 'ui-fixture.png', '--type', 'Text', '--right')
        Invoke-Ui @('wait-for', 'OpenInViewer', '-t', '3000')
        Invoke-Ui @('wait-for', 'ShowInExplorer', '-t', '3000')
        Save-Screenshot '05-file-context.png'
        Invoke-Ui @('send-keys', 'esc', '--via', 'send-input')
        $row = Invoke-Ui @('get-property', 'ui-fixture.png', '--type', 'ListItem', '--json') | ConvertFrom-Json
        if ($row.properties.IsSelected -ne 'True') { throw 'Right-click did not select the file row.' }
        Invoke-Ui @('focus', 'ui-fixture.png', '--type', 'ListItem')
        Invoke-Ui @('send-keys', 'shift+f10', '--via', 'send-input')
        Invoke-Ui @('wait-for', 'OpenInViewer', '-t', '3000')
        Invoke-Ui @('wait-for', 'ShowInExplorer', '-t', '3000')
        Invoke-Ui @('invoke', 'ShowInExplorer')
        $shell = New-Object -ComObject Shell.Application
        $deadline = [DateTime]::UtcNow.AddSeconds(10)
        do {
            $selectedFiles = @($shell.Windows() | ForEach-Object {
                if ($_.Document -and $_.Document.SelectedItems) {
                    $_.Document.SelectedItems() | ForEach-Object { $_.Path }
                }
            })
            if ($fixture -in $selectedFiles) { break }
            Start-Sleep -Milliseconds 200
        } until ([DateTime]::UtcNow -gt $deadline)
        if ($fixture -notin $selectedFiles) { throw 'File Explorer did not select the requested file.' }
    }
    Test-Ui 'Default viewer requests succeed and missing files report an error' {
        Invoke-Ui @('focus', 'ui-fixture.png', '--type', 'ListItem')
        Invoke-Ui @('click', 'ui-fixture.png', '--type', 'Text', '--right')
        Invoke-Ui @('invoke', 'OpenInViewer')
        Start-Sleep -Seconds 2
        $tree = Invoke-Ui @('inspect', '--depth', '8', '--json') | Out-String
        if ($tree.Contains('Could not complete the operation:')) { throw 'The viewer launch failed.' }
        $missing = "$fixture.missing"
        Move-Item -LiteralPath $fixture -Destination $missing
        try {
            Invoke-Ui @('focus', 'ui-fixture.png', '--type', 'ListItem')
            Invoke-Ui @('click', 'ui-fixture.png', '--type', 'Text', '--right')
            Invoke-Ui @('invoke', 'OpenInViewer')
            Invoke-Ui @('wait-for', 'Message', '--value', 'Could not complete the operation:', '--contains', '-t', '5000')
            Save-Screenshot '06-missing-file-error.png'
            Invoke-Ui @('invoke', 'SettingsItem')
            Invoke-Ui @('wait-for', 'Message', '--value', 'Could not complete the operation:', '--contains', '-t', '3000')
            Invoke-Ui @('invoke', 'FilesNavigation')
            Invoke-Ui @('wait-for', 'Message', '--value', 'Could not complete the operation:', '--contains', '-t', '3000')
            Invoke-Ui @('invoke', 'CloseButton', '--root', 'ErrorBanner', '--type', 'Button')
            $tree = Invoke-Ui @('inspect', '--depth', '8', '--json') | Out-String
            if ($tree.Contains('Could not complete the operation:')) { throw 'The banner did not dismiss.' }
            Invoke-Ui @('invoke', 'SettingsItem')
            $tree = Invoke-Ui @('inspect', '--depth', '12', '--json') | Out-String
            if ($tree.Contains('Could not complete the operation:')) { throw 'The dismissed message appeared in Settings.' }
            Invoke-Ui @('invoke', 'FilesNavigation')
            $tree = Invoke-Ui @('inspect', '--depth', '8', '--json') | Out-String
            if ($tree.Contains('Could not complete the operation:')) { throw 'Navigation restored a dismissed message.' }
            Invoke-Ui @('click', 'ui-fixture.png', '--type', 'Text', '--right')
            Invoke-Ui @('invoke', 'OpenInViewer')
            Invoke-Ui @('wait-for', 'Message', '--value', 'Could not complete the operation:', '--contains', '-t', '5000')
            Invoke-Ui @('invoke', 'CloseButton', '--root', 'ErrorBanner', '--type', 'Button')
        } finally {
            Move-Item -LiteralPath $missing -Destination $fixture
        }
    }
    Test-Ui 'Open With routes to one window and suppresses duplicate entries' {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class ImageOptimizerShellActivation
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellExecuteInfo
    {
        public int Size;
        public uint Mask;
        public IntPtr Window;
        public string Verb, File, Parameters, Directory;
        public int Show;
        public IntPtr Instance, IdList;
        public string Class;
        public IntPtr ClassKey;
        public uint HotKey;
        public IntPtr Icon, Process;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShellExecuteExW(ref ShellExecuteInfo info);
    public static void Activate(string progId, string path)
    {
        ShellExecuteInfo info = new ShellExecuteInfo
        {
            Size = Marshal.SizeOf(typeof(ShellExecuteInfo)), Mask = 0x00000001,
            File = path, Class = progId, Verb = "open", Show = 1
        };
        if (!ShellExecuteExW(ref info)) { throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()); }
    }
}
'@
        $progId = Get-ChildItem Registry::HKEY_CLASSES_ROOT | Where-Object { $_.PSChildName -like 'AppX*' } |
            Where-Object {
                (Get-ItemProperty -LiteralPath (Join-Path $_.PSPath 'Application') -ErrorAction SilentlyContinue).AppUserModelID -eq $Aumid
            } | Select-Object -First 1 -ExpandProperty PSChildName
        if (-not $progId) { throw 'No registered Open With application handler.' }
        [ImageOptimizerShellActivation]::Activate($progId, $fixture)
        Invoke-Ui @('wait-for', 'Activity', '--value', 'Ready.', '--contains', '-t', '30000')
        if ((Get-ResultCount) -ne 1) { throw 'Open With duplicated an existing submission.' }
        Invoke-Ui @('invoke', 'ClearCompleted')
        [ImageOptimizerShellActivation]::Activate($progId, $fixture)
        Invoke-Ui @('wait-for', 'ui-fixture.png', '--type', 'Text', '-t', '30000')
        Invoke-Ui @('wait-for', 'Activity', '--value', 'Ready.', '--contains', '-t', '30000')
        if ((Get-ResultCount) -ne 1) { throw 'Open With did not submit the cleared file.' }
        $windows = @(Invoke-Checked @('ui', 'list-windows', '-a', 'Crushimg', '--json') | ConvertFrom-Json)
        if (@($windows | Where-Object { $_.className -eq 'WinUIDesktopWin32WindowClass' }).Count -ne 1) {
            throw 'More than one application window.'
        }
    }
    Test-Ui 'Completed entries clear without deleting the original' {
        Invoke-Ui @('invoke', 'ClearCompleted')
        if ((Get-ResultCount) -ne 0) { throw 'Completed entry was not cleared.' }
        if (-not (Test-Path -LiteralPath $fixture)) { throw 'Clearing results deleted the file.' }
    }
    Test-Ui 'Interactive application controls have accessible names' {
        $tree = Invoke-Ui @('inspect', '--interactive', '--json') -Window $script:hwnd | ConvertFrom-Json
        function Get-Controls($nodes) {
            foreach ($node in $nodes) {
                $node
                Get-Controls $node.children
            }
        }
        $controls = @(Get-Controls @($tree.windows | ForEach-Object { $_.elements }) |
            Where-Object { $_.type -match 'Button|TabItem|ToggleSwitch' -and -not $_.isOffscreen })
        if (-not $controls.Count) { throw 'No real controls audited.' }
        if (@($controls | Where-Object { -not $_.name }).Count) { throw 'An interactive control has no accessible name.' }
    }
} catch {
    $results.Add(@{ name = 'UI test setup'; status = 'FAIL'; detail = "$_" })
} finally {
    try { Invoke-Checked @('ui', 'yield') | Out-Null }
    finally { $env:WINAPP_UI_WORKFLOW_ID = $previousWorkflow }
}

$failed = @($results | Where-Object { $_.status -eq 'FAIL' }).Count
$report = [ordered]@{
    target = 'local'; appPid = $AppPid; aumid = $Aumid
    passed = $results.Count - $failed; failed = $failed
    results = @($results.ToArray()); screenshots = @($screenshots.ToArray())
}
$report | ConvertTo-Json -Depth 6 | Set-Content (Join-Path $ArtifactDirectory 'ui-results.json')
$report | ConvertTo-Json -Depth 6
if ($failed) { exit 1 }
