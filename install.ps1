param(
  [switch]$NoAutoStart,
  [switch]$NoPause,
  [switch]$NoBrowser,
  [switch]$NoLaunch,
  [switch]$NoStop
)
$ErrorActionPreference = 'Stop'
$Version = '1.0.2'
$Repo = 'junlintianstill-debug/keyflow-snada-qieshhipin'
$Branch = 'main'
$InstallDir = Join-Path $env:LOCALAPPDATA 'KeyFlow'
$Here = if ($PSScriptRoot) { $PSScriptRoot } else { (Get-Location).Path }
$tempRoot = Join-Path $env:TEMP ('KeyFlow-install-' + [guid]::NewGuid().ToString('N').Substring(0, 8))

function Step($n, $text) { Write-Host "[$n/6] $text" -ForegroundColor Cyan }

try {
  Step 1 '查找安装包…'
  $pkg = Join-Path $Here ("release\KeyFlow-v{0}-win-x64.zip" -f $Version)
  if (-not (Test-Path -LiteralPath $pkg)) { $pkg = Join-Path $Here ("dist\KeyFlow-v{0}-win-x64.zip" -f $Version) }
  New-Item -ItemType Directory -Force -Path $tempRoot | Out-Null
  $extract = Join-Path $tempRoot 'extract'
  if (Test-Path -LiteralPath $pkg) {
    Write-Host "      使用本地安装包：$pkg"
  } else {
    $url = "https://github.com/$Repo/raw/$Branch/release/KeyFlow-v$Version-win-x64.zip"
    Write-Host "      未找到本地安装包，从 GitHub 下载：$url"
    $pkg = Join-Path $tempRoot 'KeyFlow.zip'
    Invoke-WebRequest -Uri $url -OutFile $pkg -UseBasicParsing
  }
  Expand-Archive -LiteralPath $pkg -DestinationPath $extract -Force
  $exeSrc = Get-ChildItem -LiteralPath $extract -Recurse -Filter 'KeyFlow.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
  if (-not $exeSrc) { throw '安装包里找不到 KeyFlow.exe' }
  $srcDir = $exeSrc.DirectoryName

  Step 2 '停止正在运行的 KeyFlow（不会删除你的配置）…'
  if (-not $NoStop) {
    Get-Process -Name 'KeyFlow' -ErrorAction SilentlyContinue | ForEach-Object { try { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue } catch { } }
  } else { Write-Host '      -NoStop：跳过停止进程（测试模式）' }
  Start-Sleep -Milliseconds 800
  New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null

  Step 3 "复制文件到 $InstallDir …"
  Copy-Item -Path (Join-Path $srcDir '*') -Destination $InstallDir -Recurse -Force
  $exe = Join-Path $InstallDir 'KeyFlow.exe'
  $extDir = Join-Path $InstallDir 'browser-extension'
  if (-not (Test-Path (Join-Path $extDir 'manifest.json'))) { throw '安装包里缺少 browser-extension 网页桥接扩展' }

  Step 4 '创建快捷方式…'
  $ws = New-Object -ComObject WScript.Shell
  $startMenu = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs'
  $lnk = $ws.CreateShortcut((Join-Path $startMenu 'KeyFlow 切歌中枢.lnk'))
  $lnk.TargetPath = $exe
  $lnk.WorkingDirectory = $InstallDir
  $lnk.IconLocation = $exe + ',0'
  $lnk.Description = 'KeyFlow 切歌中枢 · 全局切歌'
  $lnk.Save()
  if (-not $NoAutoStart) {
    $startup = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Startup'
    $auto = $ws.CreateShortcut((Join-Path $startup 'KeyFlow 切歌中枢.lnk'))
    $auto.TargetPath = $exe
    $auto.WorkingDirectory = $InstallDir
    $auto.IconLocation = $exe + ',0'
    $auto.Description = 'KeyFlow 切歌中枢 · 登录后自动启动'
    $auto.Save()
  }

  Step 5 '启动 KeyFlow（脱离安装进程，关闭安装窗口后继续运行）…'
  if (-not $NoLaunch) {
    Start-Process -FilePath 'explorer.exe' -ArgumentList ('"' + $exe + '"')
    Start-Sleep -Seconds 2
  } else { Write-Host '      -NoLaunch：跳过启动（测试模式）' }

  Step 6 '打开浏览器扩展页与扩展文件夹（网页桥接扩展需要你手动加载一次）…'
  if (-not $NoBrowser) {
    try { Set-Clipboard -Value $extDir } catch { }
    try {
      $edge = 'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe'
      $chrome = Join-Path $env:LOCALAPPDATA 'Google\Chrome\Application\chrome.exe'
      if (Test-Path -LiteralPath $edge) { Start-Process -FilePath $edge -ArgumentList 'edge://extensions/' }
      elseif (Test-Path -LiteralPath $chrome) { Start-Process -FilePath $chrome -ArgumentList 'chrome://extensions/' }
    } catch { }
    try { Start-Process -FilePath 'explorer.exe' -ArgumentList ('/select,"' + $extDir + '"') } catch { }
  }

  Write-Host ''
  Write-Host '================ KeyFlow 安装完成 ================' -ForegroundColor Green
  Write-Host 'KeyFlow 本体已安装并启动。'
  Write-Host ''
  Write-Host '【还差一步：在浏览器里加载网页桥接扩展（只需一次）】' -ForegroundColor Yellow
  Write-Host '1. 在刚打开的扩展页面里，打开「开发者模式」；'
  Write-Host '2. 点击「加载解压缩的扩展」；'
  Write-Host '3. 选择下面这个文件夹（路径已复制到剪贴板，可直接粘贴）：'
  Write-Host "   $extDir" -ForegroundColor White
  Write-Host '4. 回到要控制的视频网页刷新一次，看到「KeyFlow 网页切歌桥接 2.3.1」已启用即可。'
  Write-Host ''
  Write-Host '提示：尽量绑定不常用的键；电源开启时绑定键在任何窗口都会优先触发 KeyFlow，' -ForegroundColor Yellow
  Write-Host '      点中央圆形电源按钮关闭本体后，键盘才会恢复这些键原本的功能。'
  Write-Host '==================================================' -ForegroundColor Green
} catch {
  Write-Host ''
  Write-Host ('安装失败：' + $_.Exception.Message) -ForegroundColor Red
  if (-not $NoPause) { Read-Host '按回车键退出' | Out-Null }
  exit 1
} finally {
  try { if (Test-Path -LiteralPath $tempRoot) { Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue } } catch { }
}

if (-not $NoPause) { Read-Host '按回车键关闭此窗口' | Out-Null }
