<#
.SYNOPSIS
  Point the running (rootable google_apis) emulator at mitmproxy for traffic capture.
.DESCRIPTION
  adb root -> push mitmproxy CA + inject it as a system CA (scripts/inject-ca.sh, needed again
  after every emulator boot) -> set the global HTTP proxy to the host's mitmproxy (10.0.2.2:8080).
  Start the proxy separately:
    .tools\mitm-venv\Scripts\mitmweb -s scripts\mitm_addon.py -p 8080 --web-port 8081 --set web_password=todo -w captures\<name>.flow
  -Off clears the proxy again (otherwise the emulator has no network while mitmproxy is down).
#>
param([switch]$Off, [int]$Port = 8080)

$adb = Join-Path $env:LOCALAPPDATA 'Android\Sdk\platform-tools\adb.exe'

if ($Off) {
    & $adb shell settings put global http_proxy :0
    Write-Host "Proxy cleared"
    exit 0
}

$ca = Join-Path $env:USERPROFILE '.mitmproxy\mitmproxy-ca-cert.pem'
if (-not (Test-Path $ca)) { Write-Host "No mitmproxy CA yet: run mitmdump once first"; exit 1 }

& $adb root | Out-Null
Start-Sleep 2
& $adb wait-for-device

# The subject_hash_old of the mitmproxy CA is always c8750f0d.
$tmpSh = Join-Path $env:TEMP 'inject-ca.sh'
$sh = (Get-Content -Raw (Join-Path $PSScriptRoot 'inject-ca.sh')) -replace "`r`n", "`n"
[System.IO.File]::WriteAllText($tmpSh, $sh)
& $adb push $ca /data/local/tmp/c8750f0d.0 | Out-Null
& $adb push $tmpSh /data/local/tmp/inject-ca.sh | Out-Null
& $adb shell sh /data/local/tmp/inject-ca.sh /data/local/tmp/c8750f0d.0

& $adb shell settings put global http_proxy "10.0.2.2:$Port"
Write-Host "Proxy set to 10.0.2.2:$Port (host mitmproxy). Undo with: .\scripts\mitm-setup.ps1 -Off"
