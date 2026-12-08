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
