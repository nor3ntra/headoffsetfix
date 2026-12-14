param(
    [Parameter(Position = 0)]
    [string]$BonelabDir = $env:BONELAB_DIR
)

$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($BonelabDir)) {
    throw 'Pass your BONELAB install folder or set the BONELAB_DIR environment variable.'
}

$resolvedPath = (Resolve-Path -LiteralPath $BonelabDir).Path
$env:BONELAB_DIR = $resolvedPath

if (-not (Test-Path -LiteralPath (Join-Path $resolvedPath 'Mods\BoneLib.dll'))) {
    throw "BoneLib.dll was not found in '$resolvedPath\Mods'. Install BoneLib first."
}

$project = Join-Path $PSScriptRoot 'HeadOffsetFixer.csproj'
dotnet build $project --configuration Release
if ($LASTEXITCODE -ne 0) {
    throw "dotnet build failed with exit code $LASTEXITCODE."
}

Write-Host "Built HeadOffsetFixer and copied it to '$resolvedPath\Mods'."
