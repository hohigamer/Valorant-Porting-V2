<#
.SYNOPSIS
    Builds the release artifacts into ./dist (ignored by git):
      - ValorantPorting.exe                 (the app, single file)
      - ValorantPorting-Blender-X.Y.Z.zip   (the Blender add-on, bundles the rig; also embedded in the app)
      - ValorantPorting-Rig-X.Y.Z.zip       (optional standalone rig add-on, own version)
      - LICENSE.txt, THIRD-PARTY-NOTICES.txt (licenses shipped with the app)
      - SHA256SUMS.txt
    Add-on zips are built from the allowlist in tools/package_addons.py, and the
    whole folder is checked by tools/check_package.py before the build succeeds.

    -Variant builds a distribution described in release.local.psd1 (copy
    tools/release.example.psd1) into releases/<version>/<variant>, ready to publish.
.EXAMPLE
    ./tools/build.ps1 -Variant public     # Ready-to-publish build of a variant from release.local.psd1
    ./tools/build.ps1                     # Release build of everything into dist/
    ./tools/build.ps1 -Configuration Debug
    ./tools/build.ps1 -AddonOnly
    ./tools/build.ps1 -AppOnly            # App plus the add-on package it embeds
    ./tools/build.ps1 -CleanAfterBuild:$false # Keep intermediate files for incremental builds
    ./tools/build.ps1 -OutDir C:\Temp\VP          # custom output folder (default: dist/)
#>
param(
    # A variant from release.local.psd1
    [string]$Variant,
    [ValidateSet("Release", "Debug")][string]$Configuration = "Release",
    [switch]$AddonOnly,
    [switch]$AppOnly,
    [switch]$CleanAfterBuild,
    # Output folder (default: ./dist, ignored by git)
    [string]$OutDir
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$python = if (Get-Command python -ErrorAction SilentlyContinue) { "python" } else { "py" }

& (Join-Path $PSScriptRoot "set-version.ps1") -Check

# A variant names its own key and license files; a file it lists must exist. '' builds without it.
$buildProps = @()
$checkArgs = @()
if ($Variant) {
    $config = Join-Path $root "release.local.psd1"
    if (-not (Test-Path $config)) { throw "No release.local.psd1. Copy tools/release.example.psd1 to the repository root." }
    $variants = (Import-PowerShellDataFile $config).Variants
    if (-not $variants -or -not $variants.ContainsKey($Variant)) {
        throw "Unknown variant '$Variant'. release.local.psd1 defines: $($variants.Keys -join ', ')"
    }
    $settings = $variants[$Variant]
    $unknown = $settings.Keys | Where-Object { $_ -notin "GameKeyFile", "SixLaborsLicense", "OutDir" }
    if ($unknown) { throw "Variant '$Variant': unknown setting(s) $($unknown -join ', ')" }
    $file = {
        param($name)
        if (-not $settings[$name]) { return "" }
        $path = [IO.Path]::GetFullPath((Join-Path $root $settings[$name]))
        if (-not (Test-Path $path -PathType Leaf)) { throw "Variant '$Variant': $name not found: $path" }
        $path
    }
    $keyFile = & $file "GameKeyFile"
    $buildProps = "-p:VpGameKeyFile=$keyFile", "-p:VpSixLaborsLicense=$(& $file "SixLaborsLicense")"
    $checkArgs = , "--game-key=$keyFile"
    if (-not $OutDir) {
        $version = (Get-Content (Join-Path $root "VERSION") -Raw).Trim()
        $OutDir = if ($settings.OutDir) { Join-Path $root $settings.OutDir } else { Join-Path $root "releases/$version/$Variant" }
    }
}
$dist = if ($OutDir) { [IO.Path]::GetFullPath($OutDir) } else { Join-Path $root "dist" }
New-Item -ItemType Directory -Force $dist | Out-Null
# Remove previous artifacts only. Anything else makes the leak check fail
# below rather than being deleted, since -OutDir may point at a user folder.
Get-ChildItem $dist -File | Where-Object {
    $_.Name -in "ValorantPorting.exe", "LICENSE.txt", "THIRD-PARTY-NOTICES.txt", "SHA256SUMS.txt" -or $_.Name -like "ValorantPorting-*.zip"
} | Remove-Item -Force

# Packaged first: the app embeds the add-on zip of its version.
& $python (Join-Path $PSScriptRoot "package_addons.py") $dist
if ($LASTEXITCODE -ne 0) { throw "Add-on packaging failed" }
if ($AppOnly) {
    # The app only needs the main add-on archive.
    Get-ChildItem $dist -Filter "ValorantPorting-Rig-*.zip" | Remove-Item -Force
}
$addonZip = (Get-ChildItem $dist -Filter "ValorantPorting-Blender-*.zip" | Select-Object -First 1).FullName

if (-not $AddonOnly) {
    if (-not (Test-Path (Join-Path $root "external/CUE4Parse/CUE4Parse"))) {
        throw "CUE4Parse is missing. Run: git submodule update --init --recursive"
    }
    $debug = $Configuration -eq "Debug"
    $publish = Join-Path ([IO.Path]::GetTempPath()) ("vp-publish-" + [guid]::NewGuid())
    try {
        dotnet publish (Join-Path $root "app/ValorantPorting/ValorantPorting.csproj") `
            -c $Configuration -r win-x64 --no-self-contained -o $publish `
            -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
            -p:DebugType=$(if ($debug) { "Full" } else { "None" }) -p:DebugSymbols=$debug "-p:VpAddonPackage=$addonZip" @buildProps
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }
        # Only the single-file app is released; anything else in the publish folder is not.
        Copy-Item (Join-Path $publish "ValorantPorting.exe") $dist
        & $python (Join-Path $PSScriptRoot "release_notices.py") $dist
        if ($LASTEXITCODE -ne 0) { throw "License notices failed" }
    }
    finally {
        if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
    }
}


$sums = Get-ChildItem $dist -File | Sort-Object Name | ForEach-Object {
    "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name
}
[IO.File]::WriteAllLines((Join-Path $dist "SHA256SUMS.txt"), [string[]]$sums)

& $python (Join-Path $PSScriptRoot "check_package.py") @checkArgs $dist
if ($LASTEXITCODE -ne 0) { throw "Release folder failed the leak check" }

# Clean only after a successful standard release. A custom destination may
# itself be inside bin/obj, so leave custom builds alone unless opted in.
if (-not $PSBoundParameters.ContainsKey('CleanAfterBuild')) {
    $CleanAfterBuild = $Configuration -eq 'Release' -and -not $AddonOnly -and (-not $PSBoundParameters.ContainsKey('OutDir'))
}
if ($CleanAfterBuild) { & (Join-Path $PSScriptRoot "clean.ps1") }
Write-Host "Done. Artifacts in $dist"
