param([switch]$NoPause)
$ErrorActionPreference = 'SilentlyContinue'
$InstallDir = Join-Path $env:LOCALAPPDATA 'KeyFlow'
Get-Process -Name 'KeyFlow' | ForEach-Object { Stop-Process -Id $_.Id -Force }
Start-Sleep -Milliseconds 600
$startMenu = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs'
$startup = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Startup'
Remove-Item -LiteralPath (Join-Path $startMenu 'KeyFlow 切歌中枢.lnk') -Force
Remove-Item -LiteralPath (Join-Path $startup 'KeyFlow 切歌中枢.lnk') -Force
if (Test-Path -LiteralPath $InstallDir) { Remove-Item -LiteralPath $InstallDir -Recurse -Force }
Write-Host 'KeyFlow 已卸载。' -ForegroundColor Green
Write-Host '请到 Edge/Chrome 的扩展管理页手动移除「KeyFlow 网页切歌桥接」。' -ForegroundColor Yellow
if (-not $NoPause) { Read-Host '按回车键关闭此窗口' | Out-Null }
