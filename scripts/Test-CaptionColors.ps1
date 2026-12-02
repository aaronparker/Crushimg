param(
    [Parameter(Mandatory)][int]$AppPid,
    [Parameter(Mandatory)][ValidateSet('Light', 'Dark')][string]$Theme,
    [Parameter(Mandatory)][string]$ArtifactDirectory
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
public static class CaptionWindowState
{
    [DllImport("user32.dll")]
    private static extern System.IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(System.IntPtr window, out uint processId);
    public static uint ForegroundProcessId()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out uint processId);
        return processId;
    }
}
'@
$ArtifactDirectory = [IO.Path]::GetFullPath($ArtifactDirectory)
New-Item -ItemType Directory -Force -Path $ArtifactDirectory | Out-Null
$results = foreach ($button in @('Minimize', 'Maximize', 'Close')) {
    $path = Join-Path $ArtifactDirectory "$($Theme.ToLowerInvariant())-$($button.ToLowerInvariant()).png"
    & winapp ui screenshot $button -a $AppPid --root 'AppWindow Custom Title Bar' --type Button --output $path | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not capture $button." }
    $windowState = if ([CaptionWindowState]::ForegroundProcessId() -eq $AppPid) { 'Active' } else { 'Inactive' }
    $brightThreshold = if ($Theme -eq 'Dark' -and $windowState -eq 'Inactive') { 110 } else { 190 }
    $image = [Drawing.Bitmap]::new($path)
    try {
        $darkPixels = 0
        $brightPixels = 0
        $sampledPixels = 0
        for ($y = [int]($image.Height * 0.25); $y -lt $image.Height * 0.75; $y++) {
            for ($x = [int]($image.Width * 0.35); $x -lt $image.Width * 0.65; $x++) {
                $color = $image.GetPixel($x, $y)
                $sampledPixels++
                $brightness = ($color.R + $color.G + $color.B) / 3.0
                if ($brightness -lt 170) { $darkPixels++ }
                if ($brightness -gt $brightThreshold) { $brightPixels++ }
            }
        }

        $passed = if ($Theme -eq 'Light') {
            $darkPixels -ge 8 -and $brightPixels -ge $sampledPixels / 2
        } else {
            $brightPixels -ge 8 -and $darkPixels -ge $sampledPixels / 2
        }
        [pscustomobject]@{
            button = $button
            theme = $Theme
            windowState = $windowState
            status = if ($passed) { 'PASS' } else { 'FAIL' }
            darkPixels = $darkPixels
            brightPixels = $brightPixels
            screenshot = $path
        }
    } finally {
        $image.Dispose()
    }
}
$results | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $ArtifactDirectory 'caption-results.json')
$results | Format-Table button, theme, windowState, status, darkPixels, brightPixels
if (@($results | Where-Object status -eq 'FAIL').Count) { exit 1 }
