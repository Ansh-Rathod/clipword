<#
.SYNOPSIS
  Seeds a scratch store with N clips and drives the real palette through its
  keyboard paths, then prints key latency, search times and memory.

.DESCRIPTION
  Runs entirely in test mode: a scratch data folder under %TEMP%, a private
  clipboard, no global hotkey and no injected keystrokes. It never touches
  %LOCALAPPDATA%\Clipword or the installed app.

.EXAMPLE
  .\scripts\stress.ps1 -Count 20000
  .\scripts\stress.ps1 -Count 1500 -Exe .\artifacts\win-x64\Clipword.exe
#>
param(
    [int]$Count = 1500,
    [string]$Exe = (Join-Path $PSScriptRoot "..\artifacts\win-x64\Clipword.exe"),
    [string]$Out = (Join-Path $env:TEMP "clipword-stress")
)
$ErrorActionPreference = "Stop"
$Exe = (Resolve-Path $Exe).Path
$data = Join-Path $Out "data-$Count"
if (Test-Path $data) { Remove-Item -Recurse -Force $data }
New-Item -ItemType Directory -Force $data | Out-Null

$env:CLIPWORD_TEST_MODE = "1"
$env:CLIPWORD_DATA_DIR = $data
try {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $seed = Start-Process $Exe -ArgumentList "--seed", $Count, "--exit" -PassThru -Wait
    if ($seed.ExitCode -ne 0) { throw "seeding failed ($($seed.ExitCode)); see $data\clipword.log" }
    "Seeded $Count clips in $([int]$sw.Elapsed.TotalMilliseconds) ms"

    $results = Join-Path $Out "results-$Count.txt"
    if (Test-Path $results) { Remove-Item $results }
    $env:CLIPWORD_E2E = $results
    $app = Start-Process $Exe -PassThru
    if (-not $app.WaitForExit(180000)) { Stop-Process -Id $app.Id; throw "timed out" }
    if (-not (Test-Path $results)) { throw "no results; see $data\clipword.log" }
    Get-Content $results
    "Screenshot (palette window only): $([IO.Path]::ChangeExtension($results, '.png'))"
    if (-not (Select-String -Path $results -Pattern "RESULT PASS" -Quiet)) { exit 1 }
}
finally {
    Remove-Item Env:CLIPWORD_TEST_MODE, Env:CLIPWORD_DATA_DIR, Env:CLIPWORD_E2E -ErrorAction SilentlyContinue
}
