$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
Write-Host "=== PadLink Build & Verification ===" -ForegroundColor Cyan

# 1. Build Relay (Windows + Linux)
& (Join-Path $Root "relay\build.ps1")

# 2. Build Windows Host
& (Join-Path $Root "windows-host\build.ps1")

# 3. Run Windows Host self-test
$HostExe = Join-Path $Root "dist\PadLinkHost.exe"
$OutFile = Join-Path $Root "dist\selftest.out"
$ErrFile = Join-Path $Root "dist\selftest.err"
$proc = Start-Process -FilePath $HostExe -ArgumentList "--self-test" -NoNewWindow -PassThru -Wait -RedirectStandardOutput $OutFile -RedirectStandardError $ErrFile
if ($proc.ExitCode -ne 0) {
    Get-Content $ErrFile -ErrorAction SilentlyContinue
    throw "PadLinkHost --self-test failed with code $($proc.ExitCode)"
}
Get-Content $OutFile
Remove-Item $OutFile, $ErrFile -ErrorAction SilentlyContinue

# 4. Run full end-to-end verification (UDP + Direct WS + Relay WS + JPEG Streaming + Input Dry-Run)
$GoExe = "E:\dev\go\bin\go.exe"
if (-not (Test-Path $GoExe)) { $GoExe = "go" }
Push-Location $Root
try {
    Write-Host "`nRunning E2E verification suite..." -ForegroundColor Cyan
    & $GoExe run ".\tests\e2e_verify.go"
    if ($LASTEXITCODE -ne 0) {
        throw "E2E verification failed with code $LASTEXITCODE"
    }
} finally {
    Pop-Location
}
