<#
.SYNOPSIS
    Sets the project version everywhere (app + Blender addon) from a single value.
.EXAMPLE
    ./tools/set-version.ps1 2.1.0
    ./tools/set-version.ps1 -Check     # fails if the addon is out of sync with VERSION
#>
param(
    [Parameter(Position = 0)][string]$Version,
    [switch]$Check
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$versionFile = Join-Path $root "VERSION"
$initFile = Join-Path $root "addon/valorant_porting/__init__.py"
$manifestFile = Join-Path $root "addon/valorant_porting/blender_manifest.toml"

if (-not $Version) { $Version = (Get-Content $versionFile -Raw).Trim() }
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Version must look like MAJOR.MINOR.PATCH (got '$Version')" }
$tuple = "(" + ($Version.Split('.') -join ', ') + ")"

$init = Get-Content $initFile -Raw
$manifest = Get-Content $manifestFile -Raw
$newInit = [regex]::Replace($init, '"version":\s*\([^)]*\)', "`"version`": $tuple")
$newManifest = [regex]::Replace($manifest, '(?m)^version\s*=\s*"[^"]*"', "version = `"$Version`"")

if ($Check) {
    $fileVersion = (Get-Content $versionFile -Raw).Trim()
    if ($fileVersion -ne $Version -or $newInit -ne $init -or $newManifest -ne $manifest) {
        throw "Addon version is out of sync with VERSION ($fileVersion). Run ./tools/set-version.ps1"
    }
    Write-Host "Versions in sync: $Version"
    return
}

Set-Content $versionFile $Version -NoNewline
[IO.File]::WriteAllText($initFile, $newInit)
[IO.File]::WriteAllText($manifestFile, $newManifest)
Write-Host "Version set to $Version (VERSION, addon bl_info, blender_manifest.toml)"
