$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$Dist = Join-Path (Split-Path -Parent $Root) "dist"
if (-not (Test-Path $Dist)) {
    New-Item -ItemType Directory -Path $Dist -Force | Out-Null
}

$GoExe = "E:\dev\go\bin\go.exe"
if (-not (Test-Path $GoExe)) {
    $GoExe = "go"
}

Push-Location $Root
try {
    Write-Host "Building padlink-relay.exe (windows/amd64)..." -ForegroundColor Cyan
    $env:GOOS = "windows"
    $env:GOARCH = "amd64"
    $env:CGO_ENABLED = "0"
    & $GoExe build -trimpath -ldflags="-s -w" -o (Join-Path $Dist "padlink-relay.exe") .
    if ($LASTEXITCODE -ne 0) { throw "Windows relay build failed: $LASTEXITCODE" }

    Write-Host "Building padlink-relay-linux-amd64 (linux/amd64)..." -ForegroundColor Cyan
    $env:GOOS = "linux"
    $env:GOARCH = "amd64"
    $env:CGO_ENABLED = "0"
    & $GoExe build -trimpath -ldflags="-s -w" -o (Join-Path $Dist "padlink-relay-linux-amd64") .
    if ($LASTEXITCODE -ne 0) { throw "Linux relay build failed: $LASTEXITCODE" }

    Remove-Item Env:GOOS -ErrorAction SilentlyContinue
    Remove-Item Env:GOARCH -ErrorAction SilentlyContinue
    Remove-Item Env:CGO_ENABLED -ErrorAction SilentlyContinue
} finally {
    Pop-Location
}

Get-Item (Join-Path $Dist "padlink-relay*") | ForEach-Object {
    Write-Host ("Built {0} ({1:N1} KB)" -f $_.Name, ($_.Length / 1KB)) -ForegroundColor Green
}
