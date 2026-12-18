<#
.SYNOPSIS
    Builds the release artifacts into ./dist (ignored by git):
      - ValorantPorting.exe                 (the app, single file)
      - ValorantPorting-Blender-X.Y.Z.zip   (the Blender add-on, bundles the rig; the app installs it)
      - ValorantPorting-Rig-X.Y.Z.zip       (optional standalone rig add-on, own version)
      - LICENSE.txt, THIRD-PARTY-NOTICES.txt (licenses shipped with the app)
      - SHA256SUMS.txt
    Add-on zips are built from the allowlist in tools/package_addons.py, and the
    whole folder is checked by tools/check_package.py before the build succeeds.
.EXAMPLE
    ./tools/build.ps1                     # Release build of everything
    ./tools/build.ps1 -Configuration Debug
    ./tools/build.ps1 -AddonOnly
    ./tools/build.ps1 -AppOnly            # App plus the add-on package required by its installer
    ./tools/build.ps1 -CleanAfterBuild:$false # Keep intermediate files for incremental builds
    ./tools/build.ps1 -OutDir C:\Temp\VP          # custom output folder (default: dist/)
#>
param(
    [ValidateSet("Release", "Debug")][string]$Configuration = "Release",
    [switch]$AddonOnly,
    [switch]$AppOnly,
    [switch]$CleanAfterBuild,
    # Output folder (default: ./dist, ignored by git)
    [string]$OutDir
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$dist = if ($OutDir) { [IO.Path]::GetFullPath($OutDir) } else { Join-Path $root "dist" }
$python = if (Get-Command python -ErrorAction SilentlyContinue) { "python" } else { "py" }

& (Join-Path $PSScriptRoot "set-version.ps1") -Check
New-Item -ItemType Directory -Force $dist | Out-Null
# Remove previous artifacts only. Anything else makes the leak check fail
# below rather than being deleted, since -OutDir may point at a user folder.
Get-ChildItem $dist -File | Where-Object {
    $_.Name -in "ValorantPorting.exe", "LICENSE.txt", "THIRD-PARTY-NOTICES.txt", "SHA256SUMS.txt" -or $_.Name -like "ValorantPorting-*.zip"
} | Remove-Item -Force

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
            -p:DebugType=$(if ($debug) { "Full" } else { "None" }) -p:DebugSymbols=$debug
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

& $python (Join-Path $PSScriptRoot "package_addons.py") $dist
if ($LASTEXITCODE -ne 0) { throw "Add-on packaging failed" }
if ($AppOnly) {
    # The app's in-app installer only needs the main add-on archive.
    Get-ChildItem $dist -Filter "ValorantPorting-Rig-*.zip" | Remove-Item -Force
}

$sums = Get-ChildItem $dist -File | Sort-Object Name | ForEach-Object {
    "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name
}
[IO.File]::WriteAllLines((Join-Path $dist "SHA256SUMS.txt"), [string[]]$sums)

& $python (Join-Path $PSScriptRoot "check_package.py") $dist
if ($LASTEXITCODE -ne 0) { throw "Release folder failed the leak check" }

# Clean only after a successful standard release. A custom destination may
# itself be inside bin/obj, so leave custom builds alone unless opted in.
if (-not $PSBoundParameters.ContainsKey('CleanAfterBuild')) {
    $CleanAfterBuild = $Configuration -eq 'Release' -and -not $AddonOnly -and -not $OutDir
}
if ($CleanAfterBuild) { & (Join-Path $PSScriptRoot "clean.ps1") }
Write-Host "Done. Artifacts in $dist"
