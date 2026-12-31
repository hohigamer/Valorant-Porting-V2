# Kills a process that saves the preferences in a loop at random moments, then checks that what it left loads as one
# complete save (BoneSize equals BlenderPort - 20000) and never as defaults. Usage: tests/stress/settings-interrupt.ps1 [-Runs 50]
param([int]$Runs = 50)
$ErrorActionPreference = 'Stop'
$repo = Resolve-Path (Join-Path $PSScriptRoot '../..')
dotnet build (Join-Path $repo 'tests/WorkspaceChecks') -c Release -r win-x64 | Out-Null
if ($LASTEXITCODE) { throw 'WorkspaceChecks build failed' }
$exe = Join-Path $repo 'tests/WorkspaceChecks/bin/Release/net10.0-windows/win-x64/WorkspaceChecks.exe'

$env:VALORANT_PORTING_HOME = Join-Path ([IO.Path]::GetTempPath()) ('vp-settings-' + [guid]::NewGuid().ToString('N'))
$failures = 0
try
{
    for ($run = 1; $run -le $Runs; $run++)
    {
        $writer = Start-Process $exe '--settings-writer' -PassThru -WindowStyle Hidden
        Start-Sleep -Milliseconds (Get-Random -Minimum 400 -Maximum 1500)
        Stop-Process -Id $writer.Id -Force
        $writer.WaitForExit()
        $port, $bone, $length = (& $exe '--settings-read') -split ' '
        $ok = [int]$port -ge 20000 -and [int]$bone -eq [int]$port - 20000
        if (-not $ok) { $failures++ }
        Write-Host ("{0,3} {1} port {2} bone {3}" -f $run, $(if ($ok) { 'PASS' } else { 'FAIL' }), $port, $bone)
    }
}
finally { Remove-Item -Recurse -Force $env:VALORANT_PORTING_HOME -ErrorAction SilentlyContinue }
Write-Host "$($Runs - $failures)/$Runs interrupted saves left complete preferences"
exit $failures
