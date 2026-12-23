param([string]$Version = '1.0.2')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $fx 'csc.exe'
if (-not (Test-Path $csc)) { throw "Cannot find .NET Framework C# compiler at $csc" }

$bin = Join-Path $root 'bin'
$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $bin, $dist | Out-Null
$exe = Join-Path $bin 'KeyFlow.exe'

# Pack the browser bridge as a signed CRX with the fixed KeyFlow key.  Edge policy
# self-hosting (ExtensionInstallForcelist) uses this CRX and WebBridge's update.xml.
$extDir = Join-Path $root 'browser-extension'
$crx = Join-Path $root 'browser-extension.crx'
$pem = Join-Path $root 'browser-extension.pem'
if (Test-Path $crx) { Remove-Item -LiteralPath $crx -Force }
$packer = Join-Path $env:LOCALAPPDATA 'Google\Chrome\Application\chrome.exe'
if (-not (Test-Path $packer)) { $packer = Join-Path ${env:ProgramFiles(x86)} 'Microsoft\Edge\Application\msedge.exe' }
if (-not (Test-Path $packer)) { throw 'No Chrome/Edge binary available to pack the extension' }
if (Test-Path $pem) { & $packer "--pack-extension=$extDir" "--pack-extension-key=$pem" --no-message-box }
else { & $packer "--pack-extension=$extDir" --no-message-box }
for ($i = 0; $i -lt 40 -and -not (Test-Path $crx); $i++) { Start-Sleep -Milliseconds 250 }
if (-not (Test-Path $crx)) { throw "CRX packing failed: $crx" }
$sources = @('AppCore.cs', 'MainForm.cs', 'MediaBridge.cs', 'WebBridge.cs') | ForEach-Object { Join-Path $root $_ }

& $csc /nologo /target:winexe /optimize+ /platform:anycpu `
    "/win32manifest:$(Join-Path $root 'app.manifest')" `
    "/out:$exe" `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll `
    @sources
if ($LASTEXITCODE -ne 0) { throw "Compilation failed with exit code $LASTEXITCODE" }

$name = "KeyFlow-v$Version-win-x64"
$stage = Join-Path $dist $name
if (Test-Path $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
New-Item -ItemType Directory -Force $stage | Out-Null
Copy-Item $exe, (Join-Path $root 'media_bridge.ps1'), (Join-Path $root 'README.md'), (Join-Path $root 'LICENSE'), $crx $stage
Copy-Item (Join-Path $root 'browser-extension') (Join-Path $stage 'browser-extension') -Recurse
if (Test-Path (Join-Path $root 'docs')) { Copy-Item (Join-Path $root 'docs') (Join-Path $stage 'docs') -Recurse }
foreach ($extra in @('install.ps1', 'uninstall.ps1', '一键安装.bat', '一键卸载.bat')) {
    $p = Join-Path $root $extra
    if (Test-Path -LiteralPath $p) { Copy-Item -LiteralPath $p -Destination $stage }
}
$zip = Join-Path $dist "$name.zip"
if (Test-Path $zip) { Remove-Item -LiteralPath $zip -Force }
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -CompressionLevel Optimal
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash
Write-Host "Built: $exe"
Write-Host "Release: $zip"
Write-Host "SHA256: $hash"
