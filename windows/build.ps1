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
dotnet publish src\Clipword\Clipword.csproj -c Release -r $Rid -o $out
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
"Built $out\Clipword.exe"
