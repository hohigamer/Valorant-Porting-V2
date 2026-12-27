<#
.SYNOPSIS
    Remove generated .NET outputs only. Use -WhatIf for a dry run.
#>
[CmdletBinding(SupportsShouldProcess)]
param()
$ErrorActionPreference = "Stop"
$root = (Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).Path
$projects = @(
    'app\ValorantPorting',
    'app\ValorantPorting.Core',
    'app\ValorantPorting.Infrastructure',
    'external\CUE4Parse\CUE4Parse',
    'external\CUE4Parse\CUE4Parse-Conversion',
    'tests\WorkspaceChecks'
)
foreach ($project in $projects) {
    foreach ($output in 'bin','obj') {
        $target = Join-Path (Join-Path $root $project) $output
        if (-not (Test-Path -LiteralPath $target -PathType Container)) { continue }
        $resolved = (Resolve-Path -LiteralPath $target).Path
        if ($resolved -ne $target -or !$resolved.StartsWith("$root\",[StringComparison]::OrdinalIgnoreCase)) {
            throw "Unexpected output directory $resolved"
        }
        for ($current = $resolved; $current -ne $root; $current = Split-Path -Parent $current) {
            if ((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "Refusing to clean through link $current"
            }
        }
        if (Get-ChildItem -LiteralPath $resolved -Recurse -Force -Attributes ReparsePoint) {
            throw "Refusing to clean links under $resolved"
        }
        if ($PSCmdlet.ShouldProcess($resolved,'Remove generated .NET outputs')) {
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}
