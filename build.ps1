<#
.SYNOPSIS
  Publish Texticle as a self-contained Windows build into dist/<rid>.

.EXAMPLE
  .\build.ps1
  .\build.ps1 -Rid win-x64 -Config Release
#>
param(
  [string]$Rid    = "win-x64",
  [string]$Config = "Release"
)

$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

# Publish cannot overwrite a running exe; it fails part-way and leaves a stale
# binary behind that looks like a successful build.
$running = Get-Process -Name Texticle -ErrorAction SilentlyContinue |
           Where-Object { $_.Path -and $_.Path.StartsWith($PSScriptRoot, [StringComparison]::OrdinalIgnoreCase) }
if ($running) {
    Write-Host "Stopping $(@($running).Count) Texticle instance(s) running from this repository..." -ForegroundColor Yellow
    $running | Stop-Process -Force
    Start-Sleep -Milliseconds 500
}

$pubDir = Join-Path $PSScriptRoot "dist\$Rid"
if (Test-Path $pubDir) {
    Write-Host "Clearing $pubDir ..." -ForegroundColor Cyan
    Remove-Item $pubDir -Recurse -Force
}

# Published as a folder (WinUI 3 + self-contained Windows App SDK cannot be a
# single-file build); the installer copies the whole directory.
Write-Host "Publishing Texticle for $Rid ($Config)..." -ForegroundColor Cyan
dotnet publish (Join-Path $PSScriptRoot "Texticle.csproj") -c $Config -r $Rid --self-contained `
    -p:PublishSingleFile=false -p:DebugType=embedded `
    -o $pubDir --nologo
if ($LASTEXITCODE -ne 0) {
    Write-Host "PUBLISH FAILED - the binary in $pubDir is STALE." -ForegroundColor Red
    exit $LASTEXITCODE
}

foreach ($required in @("Texticle.exe", "Texticle.dll", "Texticle.pri", "Assets\Texticle.ico", "Assets\TextDocument.ico")) {
    $p = Join-Path $pubDir $required
    if (-not (Test-Path $p)) { throw "Publish reported success but $p is missing." }
}
if (-not (Get-ChildItem $pubDir -Filter *.xbf)) { throw "Publish is missing the compiled XAML (*.xbf)." }

$exe   = Join-Path $pubDir "Texticle.exe"
$files = Get-ChildItem $pubDir -Recurse -File
Write-Host "`nDone. Output: $pubDir" -ForegroundColor Green
Write-Host ("  Texticle.exe: {0} MB" -f [math]::Round((Get-Item $exe).Length / 1MB, 1))
Write-Host ("  payload:      {0} files, {1} MB total" -f `
    $files.Count, [math]::Round(($files | Measure-Object Length -Sum).Sum / 1MB, 1))
