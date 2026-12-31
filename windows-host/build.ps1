$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$Dist = Join-Path (Split-Path -Parent $Root) "dist"
if (-not (Test-Path $Dist)) {
    New-Item -ItemType Directory -Path $Dist -Force | Out-Null
}

$FxDir = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$Csc = Join-Path $FxDir "csc.exe"
$WpfDir = Join-Path $FxDir "WPF"
$WinMeta = "C:\Windows\System32\WinMetadata"
$OutExe = Join-Path $Dist "PadLinkHost.exe"
$Manifest = Join-Path $Root "app.manifest"

if (-not (Test-Path $Csc)) {
    throw "csc.exe not found: $Csc"
}

$Sources = @(
    (Join-Path $Root "src\HostConfig.cs"),
    (Join-Path $Root "src\BinaryProtocol.cs"),
    (Join-Path $Root "src\QrCodeGenerator.cs"),
    (Join-Path $Root "src\NativeInterop.cs"),
    (Join-Path $Root "src\InputInjector.cs"),
    (Join-Path $Root "src\ScreenStreamer.cs"),
    (Join-Path $Root "src\NetworkDiscovery.cs"),
    (Join-Path $Root "src\WebSocketServer.cs"),
    (Join-Path $Root "src\RelayConnector.cs"),
    (Join-Path $Root "src\BleGattServer.cs"),
    (Join-Path $Root "src\HostController.cs"),
    (Join-Path $Root "src\MainWindow.cs"),
    (Join-Path $Root "src\Program.cs")
)

$ArgsList = @(
    "/nologo",
    "/target:winexe",
    "/platform:x64",
    "/optimize+",
    "/utf8output",
    "/win32manifest:$Manifest",
    "/out:$OutExe",
    "/reference:System.dll",
    "/reference:System.Core.dll",
    "/reference:System.Drawing.dll",
    "/reference:System.Windows.Forms.dll",
    "/reference:System.Runtime.Serialization.dll",
    "/reference:System.Xml.dll",
    "/reference:$FxDir\System.Runtime.dll",
    "/reference:$FxDir\System.Threading.Tasks.dll",
    "/reference:$FxDir\System.Runtime.InteropServices.WindowsRuntime.dll",
    "/reference:$FxDir\System.Xaml.dll",
    "/reference:$WpfDir\WindowsBase.dll",
    "/reference:$WpfDir\PresentationCore.dll",
    "/reference:$WpfDir\PresentationFramework.dll",
    "/reference:$WinMeta\Windows.Foundation.winmd",
    "/reference:$WinMeta\Windows.Devices.winmd",
    "/reference:$WinMeta\Windows.Storage.winmd",
    "/reference:$WinMeta\Windows.Security.winmd"
) + $Sources

Write-Host "Compiling PadLinkHost.exe (x64 + WinRT BLE GATT + Windows Ink)..." -ForegroundColor Cyan
& $Csc @ArgsList
if ($LASTEXITCODE -ne 0) {
    throw "PadLinkHost.exe compilation failed with exit code $LASTEXITCODE"
}

$FileInfo = Get-Item $OutExe
$RootExe = Join-Path (Split-Path -Parent $Root) "PadLinkHost.exe"
Copy-Item -Force $OutExe $RootExe
Write-Host ("Compiled {0} ({1:N1} KB) and copied to {2}" -f $FileInfo.FullName, ($FileInfo.Length / 1KB), $RootExe) -ForegroundColor Green
