param(
    [string] $OutputDirectory = (Join-Path $PSScriptRoot "..\artifacts\test-variants-$([guid]::NewGuid().ToString('N'))")
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '..\src\Crushimg\Crushimg.csproj'
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) {
    throw "Output directory already exists: $output. Choose a new directory."
}
New-Item -ItemType Directory -Path $output | Out-Null

foreach ($target in @(
    @{ Architecture = 'x64'; Platform = 'x64' },
    @{ Architecture = 'arm64'; Platform = 'ARM64' }
)) {
    $architecture = $target.Architecture
    $package = Join-Path $output "Crushimg-$architecture.msix"
    & winapp package $project --configuration Release --arch $architecture --no-sign --output $package
    if ($LASTEXITCODE -ne 0) {
        throw "MSIX build for $architecture failed with exit code $LASTEXITCODE."
    }

    $publish = Join-Path $output "unpackaged-$architecture"
    & dotnet publish $project --configuration Release --runtime "win-$architecture" `
        "-p:Platform=$($target.Platform)" -p:WindowsPackageType=None --output $publish --nologo
    if ($LASTEXITCODE -ne 0) {
        throw "Unpackaged publish for $architecture failed with exit code $LASTEXITCODE."
    }
    & (Join-Path $PSScriptRoot 'Test-PublishedAssets.ps1') -PublishDirectory $publish
}

Write-Host "Test variants: $output"
