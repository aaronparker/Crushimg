param(
    [Parameter(Mandatory)] [ValidateSet('x64', 'ARM64')] [string] $Platform,
    [Parameter(Mandatory)] [string] $Configuration
)

$ErrorActionPreference = 'Stop'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path $vswhere)) {
    throw 'Visual Studio Build Tools with Desktop development with C++ are required.'
}
$installation = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $installation) {
    throw 'Visual Studio Build Tools with Desktop development with C++ are required.'
}
$msbuild = Join-Path $installation 'MSBuild\Current\Bin\MSBuild.exe'
$project = Join-Path $PSScriptRoot '..\src\ImageOptimizer.ShellExtension\ImageOptimizer.ShellExtension.vcxproj'
# A dotnet MSBuild parent sets these for its own SDK; do not pass them to Visual Studio MSBuild.
Remove-Item Env:MSBuildSDKsPath, Env:MSBUILD_EXE_PATH -ErrorAction SilentlyContinue
& $msbuild $project -nologo -verbosity:quiet "-p:Platform=$Platform" "-p:Configuration=$Configuration"
if ($LASTEXITCODE -ne 0) {
    throw "Shell extension build failed with exit code $LASTEXITCODE."
}
