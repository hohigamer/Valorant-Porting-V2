<#
.SYNOPSIS
    Publishes a built version on GitHub: tags HEAD, pushes the tag and creates the release with
    only the app and the main add-on. Build it first with ./tools/build.ps1 -Variant <name>.
    Every check runs before anything is published, and a published release is never replaced.
    See docs/developer/versioning.md.
.EXAMPLE
    ./tools/publish.ps1 -DryRun     # Checks only, publishes nothing
    ./tools/publish.ps1             # Publishes vX.Y.Z from main with the notes in local/NOTES-X.Y.Z.md
    ./tools/publish.ps1 -Beta 1     # Pre-release vX.Y.Z-beta.1 from any branch, never offered by the updater
#>
param(
    # The variant from release.local.psd1 whose build is published
    [string]$Variant = "public",
    # Release notes (default: local/NOTES-<version>.md, or local/NOTES-<version>-beta.<n>.md)
    [string]$NotesFile,
    # Publishes a pre-release instead of a release
    [ValidateRange(1, 99)][int]$Beta,
    [switch]$DryRun,
    # Skips the confirmation prompt
    [switch]$Force
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$repo = "hohigamer/Valorant-Porting-V2"

# Runs a native command without letting its stderr stop the script (Windows PowerShell 5.1).
function Run {
    $exe, $arguments = $args
    $ErrorActionPreference = "Continue"
    $output = & $exe @arguments 2>&1 | ForEach-Object { "$_" }
    [pscustomobject]@{ Code = $LASTEXITCODE; Output = ($output -join "`n").Trim() }
}
function Check {
    $result = Run @args
    if ($result.Code) { throw "$($args -join ' ') failed:`n$($result.Output)" }
    $result.Output
}

& (Join-Path $PSScriptRoot "set-version.ps1") -Check
$version = (Get-Content (Join-Path $root "VERSION") -Raw).Trim()
$tag = if ($Beta) { "v$version-beta.$Beta" } else { "v$version" }
$problems = [Collections.Generic.List[string]]::new()

# Source: a clean commit, pushed, on main for a release
$branch = Check git -C $root branch '--show-current'
if (-not $Beta -and $branch -ne "main") { $problems.Add("Releases are published from main (current branch: '$branch').") }
if (Check git -C $root status '--porcelain') { $problems.Add("The working tree has uncommitted changes.") }
$head = Check git -C $root rev-parse HEAD
if ((Run gh auth status).Code) { $problems.Add("The GitHub CLI is not signed in: run gh auth login.") }
if ($branch -and ((Run git -C $root fetch '--quiet' origin $branch).Code -or
        (Run git -C $root rev-parse "origin/$branch").Output -ne $head)) {
    $problems.Add("HEAD is not the pushed state of origin/$branch. Push or pull first.")
}

# Tag and release: a tag on HEAD without a release is resumed, anything else is refused
$localTag = Run git -C $root rev-parse '--verify' '--quiet' "refs/tags/$tag^{commit}"
if (-not $localTag.Code -and $localTag.Output -ne $head) { $problems.Add("Tag $tag already exists on another commit.") }
# An annotated tag is listed twice; the peeled ^{} line gives its commit.
$remoteTag = (Check git -C $root ls-remote origin "refs/tags/$tag" "refs/tags/$tag^{}") -split "`n" |
    Where-Object { $_ } | Sort-Object { $_ -notlike '*^{}' } | ForEach-Object { ($_ -split '\s+')[0] } | Select-Object -First 1
if ($remoteTag -and $remoteTag -ne $head) { $problems.Add("Tag $tag already exists on GitHub on another commit.") }
if (-not (Run gh release view $tag -R $repo).Code) {
    $problems.Add("Release $tag already exists. A published release is never replaced: publish a new version.")
}

# Version order: a release older than the latest one is published without becoming the latest
$makeLatest = $false
if (-not $Beta) {
    $latest = Run gh api "repos/$repo/releases/latest" '--jq' '.tag_name'
    $makeLatest = $true
    if (-not $latest.Code -and $latest.Output -match '^v(\d+\.\d+\.\d+)$') {
        $current = [version]$Matches[1]
        if ([version]$version -le $current) {
            $makeLatest = $false
            Write-Warning "$tag is not newer than the latest release v${current}: it will not become the latest release."
        }
    }
    $changelog = Get-Content (Join-Path $root "CHANGELOG.md") -Raw
    if ($changelog -notmatch "(?m)^## \[$([regex]::Escape($version))\] - \d{4}-\d{2}-\d{2}\s*$") {
        $problems.Add("CHANGELOG.md has no '## [$version] - YYYY-MM-DD' section.")
    }
}

# Notes
if (-not $NotesFile) { $NotesFile = Join-Path $root ("local/NOTES-" + $tag.Substring(1) + ".md") }
if (-not (Test-Path $NotesFile -PathType Leaf) -or -not "$(Get-Content $NotesFile -Raw)".Trim()) {
    $problems.Add("Release notes not found or empty: $NotesFile")
}

# Build: made by tools/build.ps1 -Variant from this exact commit, unchanged since
$folder = Join-Path $root "releases/$version/$Variant"
$config = Join-Path $root "release.local.psd1"
if (Test-Path $config) {
    $variants = (Import-PowerShellDataFile $config).Variants
    $settings = if ($variants) { $variants[$Variant] }
    if ($settings -and $settings.OutDir) { $folder = Join-Path $root $settings.OutDir }
}
$assets = @("ValorantPorting.exe", "ValorantPorting-Blender-$version.zip") | ForEach-Object { Join-Path $folder $_ }
$hashes = @{}
if ($assets | Where-Object { -not (Test-Path $_ -PathType Leaf) }) {
    $problems.Add("Build not found in $folder. Run ./tools/build.ps1 -Variant $Variant.")
} else {
    $built = (Get-Item $assets[0]).VersionInfo.ProductVersion
    if ($built -ne "$version+$head") { $problems.Add("ValorantPorting.exe was built from '$built', not $version+$head. Build again.") }
    $sums = @{}
    Get-Content (Join-Path $folder "SHA256SUMS.txt") -ErrorAction SilentlyContinue | ForEach-Object {
        if ($_ -match '^([0-9a-f]{64})\s+\*?(.+)$') { $sums[$Matches[2]] = $Matches[1] }
    }
    foreach ($asset in $assets) {
        $name = Split-Path $asset -Leaf
        $hashes[$name] = (Get-FileHash $asset -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($sums[$name] -ne $hashes[$name]) { $problems.Add("$name does not match SHA256SUMS.txt. Build again.") }
    }
}

$kind = if ($Beta) { "pre-release" } elseif ($makeLatest) { "release (latest)" } else { "release (not latest)" }
Write-Host ""
Write-Host "  $tag  $kind"
Write-Host "  commit  $head ($branch)"
Write-Host "  notes   $NotesFile"
$assets | ForEach-Object { Write-Host "  asset   $_" }
Write-Host ""
if ($problems.Count) {
    $problems | ForEach-Object { Write-Host "  x $_" -ForegroundColor Red }
    Write-Host "Nothing was published."
    exit 1
}
if ($DryRun) { Write-Host "All checks passed. Nothing was published (-DryRun)."; return }
if (-not $Force -and (Read-Host "Publish $tag? Type the tag to confirm") -ne $tag) { Write-Host "Cancelled. Nothing was published."; exit 1 }

if ($localTag.Code) {
    $title = if ($Beta) { "Valorant Porting $version beta $Beta" } else { "Valorant Porting $version" }
    Check git -C $root tag '-a' $tag '-m' $title $head | Out-Null
}
if (-not $remoteTag) { Check git -C $root push origin "refs/tags/$tag" | Out-Null }
$options = @('--verify-tag', '--title', "Valorant Porting $tag", '--notes-file', $NotesFile)
$options += if ($Beta) { '--prerelease', '--latest=false' } elseif ($makeLatest) { '--latest' } else { '--latest=false' }
Check gh release create $tag @assets -R $repo @options | Out-Null

# The updater trusts the digests GitHub publishes: they must be the files that were checked.
$release = Check gh api "repos/$repo/releases/tags/$tag" | ConvertFrom-Json
$published = @($release.assets | ForEach-Object { "$($_.name) $($_.digest)" })
$expected = $hashes.Keys | ForEach-Object { "$_ sha256:$($hashes[$_])" }
if ($published.Count -ne $expected.Count -or (Compare-Object $published $expected)) {
    throw "The published assets do not match the build:`n$($published -join "`n")"
}
Write-Host "Published $tag : https://github.com/$repo/releases/tag/$tag" -ForegroundColor Green
