param(
    [Parameter(Mandatory)]
    [string] $PublishDirectory
)

$ErrorActionPreference = 'Stop'

foreach ($asset in @('png.png', 'jpeg.png', 'image.png', 'Square44x44Logo.scale-200.png')) {
    $path = Join-Path $PublishDirectory "Assets\$asset"
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "Published application asset is missing: $path"
    }
}

Add-Type -AssemblyName System.Drawing
$targetSizes = @(16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 256)
$variants = @('', '_altform-unplated', '_altform-lightunplated')
foreach ($size in $targetSizes) {
    foreach ($variant in $variants) {
        $asset = "AppList.targetsize-$size$variant.png"
        $path = Join-Path $PublishDirectory "Assets\$asset"
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            throw "Published application asset is missing: $path"
        }

        $image = [System.Drawing.Image]::FromFile($path)
        try {
            if ($image.Width -ne $size -or $image.Height -ne $size) {
                throw "Published app icon must be ${size}x${size}: $path"
            }
        }
        finally {
            $image.Dispose()
        }
    }
}
