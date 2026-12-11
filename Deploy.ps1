# Builds the mod (Debug or Release) and copies the generated mod root into RimWorld/Mods.
# Usage: .\Deploy.ps1 [-Configuration Debug|Release] [-RimWorldPath <path>]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',
    [string]$RimWorldPath = 'D:\games\Steam\steamapps\common\RimWorld'
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { $dotnet = 'dotnet' }

& $dotnet build (Join-Path $root 'Source\ColonyCast\ColonyCast.csproj') -c $Configuration --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)" }

$dest = Join-Path $RimWorldPath 'Mods\ColonyCast'
New-Item -ItemType Directory -Force -Path $dest | Out-Null
foreach ($name in 'About', 'Defs', 'Languages', 'Textures', '1.7') {
    $src = Join-Path $root $name
    if (Test-Path $src) { Copy-Item $src -Destination $dest -Recurse -Force }
}
Copy-Item (Join-Path $root 'LoadFolders.xml') -Destination $dest -Force
Write-Output "Deployed $Configuration build to $dest"
