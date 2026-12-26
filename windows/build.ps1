<#
.SYNOPSIS
  Builds Clipword for Windows (Release, Native AOT) into windows\artifacts\<rid>.

.EXAMPLE
  .\build.ps1                # win-x64
  .\build.ps1 -Rid win-arm64
  .\build.ps1 -Test          # also run the unit tests first
#>
param(
    [ValidateSet("win-x64", "win-arm64")] [string]$Rid = "win-x64",
    [switch]$Test
)
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

# The AOT linker finds the MSVC tools through vswhere.
$installer = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer"
if (Test-Path $installer) { $env:PATH = "$installer;$env:PATH" }

if ($Test) {
    dotnet test tests\Clipword.Tests\Clipword.Tests.csproj
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

$out = Join-Path $PSScriptRoot "artifacts\$Rid"

# A running Clipword locks its exe: Windows forbids overwriting it but allows
# renaming it, so a build doesn't have to wait for the app to be closed. Move
# the locked exe aside; the running process is unaffected and picks up the new
# build the next time it launches.
$exe = Join-Path $out "Clipword.exe"
Get-ChildItem $out -Filter "Clipword.old-*.exe" -ErrorAction SilentlyContinue | Remove-Item -ErrorAction SilentlyContinue
if (Test-Path $exe) {
    try {
        $probe = [IO.File]::Open($exe, [IO.FileMode]::Open, [IO.FileAccess]::Write, [IO.FileShare]::None)
        $probe.Close()
    }
    catch {
        $aside = Join-Path $out ("Clipword.old-{0:yyyyMMdd-HHmmss}.exe" -f (Get-Date))
        "Clipword is running; moving the locked exe aside to $(Split-Path $aside -Leaf)"
        Move-Item $exe $aside
    }
}

dotnet publish src\Clipword\Clipword.csproj -c Release -r $Rid -o $out
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
"Built $out\Clipword.exe"
