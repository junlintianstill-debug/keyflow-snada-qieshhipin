param([string]$Action = 'list', [string]$Match = '', [string]$ExpectedTitle = '')
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { }

# Windows SMTC is the primary backend. Some mainstream desktop players do not register SMTC
# unless a special mode is enabled. For those we use their standard global hotkeys, but only
# when the selected process is actually running and only for the known app family.
$hotkeyApps = @(
    @{ Provider = 'cloudmusic|netease'; Process = '^(cloudmusic|netease)'; Name = 'NetEaseCloudMusic'; ToggleKey = 0x50 },
    @{ Provider = 'qqmusic'; Process = '^qqmusic'; Name = 'QQMusic'; ToggleKey = 0x74 },
    @{ Provider = 'kugou'; Process = '^(kugou|kgmusic)'; Name = 'KuGou'; ToggleKey = 0x50 },
    @{ Provider = 'kwmusic|kuwo'; Process = '^(kwmusic|kuwo)'; Name = 'KuWo'; ToggleKey = 0x50 }
)

function Get-HotkeyApp([string]$pattern) {
    if (-not $pattern) { return $null }
    foreach ($h in $hotkeyApps) {
        if ($pattern -match $h.Provider) {
            $procs = Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -match $h.Process }
            $p = $procs | Where-Object { $_.MainWindowTitle } | Select-Object -First 1
            if (-not $p) { $p = $procs | Select-Object -First 1 }
            if ($p) {
                $p.Refresh()
                $title = ''
                try { $title = [string]$p.MainWindowTitle } catch { }
                if (-not $title) { $title = [string]$h.Name }
                return @{ Name = $h.Name; ProcName = [string]$p.ProcessName; Title = $title; ToggleKey = [int]$h.ToggleKey }
            }
        }
    }
    return $null
}

function Send-HotkeyAction([string]$kind, [int]$toggleKey) {
    if (-not ('KeyFlowHotkeyNative' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class KeyFlowHotkeyNative {
    [DllImport("user32.dll")]
    public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
}
'@
    }
    $tag = [UIntPtr]([uint64]0x4B46484B)
    $vk = if ($kind -eq 'next') { 0x27 } elseif ($kind -eq 'prev') { 0x25 } else { $toggleKey }
    [KeyFlowHotkeyNative]::keybd_event(0x11, 0, 0, $tag)
    Start-Sleep -Milliseconds 35
    [KeyFlowHotkeyNative]::keybd_event(0x12, 0, 0, $tag)
    Start-Sleep -Milliseconds 35
    [KeyFlowHotkeyNative]::keybd_event([byte]$vk, 0, 1, $tag)
    Start-Sleep -Milliseconds 55
    [KeyFlowHotkeyNative]::keybd_event([byte]$vk, 0, 3, $tag)
    Start-Sleep -Milliseconds 35
    [KeyFlowHotkeyNative]::keybd_event(0x12, 0, 2, $tag)
    [KeyFlowHotkeyNative]::keybd_event(0x11, 0, 2, $tag)
}

Add-Type -AssemblyName System.Runtime.WindowsRuntime
$null = [Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager, Windows.Media.Control, ContentType = WindowsRuntime]
$asTaskGeneric = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
    $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1'
})[0]
function Await($op, [Type]$rt) {
    $t = $asTaskGeneric.MakeGenericMethod($rt).Invoke($null, @($op))
    $t.Wait() | Out-Null
    $t.Result
}
try {
    $mgr = Await ([Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager]::RequestAsync()) ([Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager])
    $sessions = $mgr.GetSessions()
    $matched = $false
    $listed = $false
    foreach ($s in $sessions) {
        $id = [string]$s.SourceAppUserModelId
        if ($Match -and $id -notmatch $Match) { continue }
        $p = $s.GetPlaybackInfo()
        $c = $p.Controls
        $title = ''
        try {
            $mp = Await ($s.TryGetMediaPropertiesAsync()) ([Windows.Media.Control.GlobalSystemMediaTransportControlsSessionMediaProperties])
            $title = ([string]$mp.Title) -replace '[\r\n]+', ' '
        } catch { }
        # Guard BEFORE any TrySkip/TryToggle call: a different audible tab must never be touched.
        if ($ExpectedTitle) {
            $norm = { param($x) ([string]$x).ToLowerInvariant() -replace '哔哩哔哩|bilibili|b站|[^\p{L}\p{Nd}]', '' }
            $want = & $norm $ExpectedTitle
            $got = & $norm $title
            if ($want.Length -lt 4 -or $got.Length -lt 4 -or (($want.IndexOf($got) -lt 0) -and ($got.IndexOf($want) -lt 0))) {
                Write-Output ('SKIP title-mismatch title=' + $title)
                continue
            }
        }
        $line = 'app=' + $id + ' status=' + [string]$p.PlaybackStatus + ' next=' + [string]$c.IsNextEnabled + ' prev=' + [string]$c.IsPreviousEnabled + ' title=' + $title
        if ($Action -eq 'list') {
            Write-Output $line
            $listed = $true
            continue
        }
        $matched = $true
        Write-Output ('BEFORE ' + $line)
        if ($Action -eq 'next') {
            if ($c.IsNextEnabled) {
                $ok = Await ($s.TrySkipNextAsync()) ([bool])
                Write-Output ('RESULT=' + [string]$ok)
            } else { Write-Output 'RESULT=False reason=next-disabled' }
        } elseif ($Action -eq 'prev') {
            if ($c.IsPreviousEnabled) {
                $ok = Await ($s.TrySkipPreviousAsync()) ([bool])
                Write-Output ('RESULT=' + [string]$ok)
            } else { Write-Output 'RESULT=False reason=prev-disabled' }
        } elseif ($Action -eq 'toggle') {
            try {
                $ok = Await ($s.TryTogglePlayPauseAsync()) ([bool])
                Write-Output ('RESULT=' + [string]$ok)
            } catch { Write-Output 'RESULT=False reason=toggle-not-supported' }
        }
        break
    }

    if ($Action -eq 'list' -and -not $listed -and $Match) {
        $app = Get-HotkeyApp $Match
        if ($app) {
            Write-Output ('app=hotkey:' + $app.ProcName + ' status=Playing next=True prev=True title=' + $app.Title)
        }
    }
    if ($Action -ne 'list' -and -not $matched) {
        $app = Get-HotkeyApp $Match
        if ($app) {
            Send-HotkeyAction $Action $app.ToggleKey
            Start-Sleep -Milliseconds 120
            Write-Output ('FALLBACK=app-global-hotkey;app=' + $app.Name)
            Write-Output 'RESULT=True reason=app-global-hotkey'
        } else {
            Write-Output 'RESULT=False reason=no-session'
        }
    }
} catch {
    if ($Action -eq 'list') {
        $app = Get-HotkeyApp $Match
        if ($app) { Write-Output ('app=hotkey:' + $app.ProcName + ' status=Playing next=True prev=True title=' + $app.Title) }
        else { Write-Output ('ERROR ' + $_.Exception.Message) }
    } elseif ($Action -ne 'list') {
        $app = Get-HotkeyApp $Match
        if ($app) { Send-HotkeyAction $Action $app.ToggleKey; Write-Output 'RESULT=True reason=app-global-hotkey' }
        else { Write-Output ('ERROR ' + $_.Exception.Message) }
    }
}
