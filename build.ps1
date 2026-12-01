<#
.SYNOPSIS
  Build, align and sign the patched To Do APK.
.DESCRIPTION
  apktool b -> zipalign -p 4 -> apksigner sign -> apksigner verify [-> adb install]
  On first run a signing keystore (todo-release.jks) and its password file
  (keystore.pass) are created in the repo root. Both are gitignored.
  BACK THEM UP: without the same key, updates require uninstalling the app (local data loss).
  Builds the decoded app in app\ (made by scripts\setup.ps1) if it exists, else the repo root.
.EXAMPLE
  .\build.ps1            # build dist\todo-patched.apk
  .\build.ps1 -Install   # build and install on the connected device/emulator
  .\build.ps1 -Clean     # full rebuild, ignoring apktool's build/ cache
#>
param(
    [switch]$Install,
    [switch]$Clean,   # force full rebuild (apktool -f), ignoring apktool's build/ cache
    [string]$Out = "dist\todo-patched.apk"
)

$ErrorActionPreference = 'Continue'
$root = $PSScriptRoot
Set-Location $root
$app = if (Test-Path (Join-Path $root 'app\apktool.yml')) { Join-Path $root 'app' } else { $root }

function Fail($msg) { Write-Host "ERROR: $msg" -ForegroundColor Red; exit 1 }
function Step($msg) { Write-Host "==> $msg" -ForegroundColor Cyan }

# --- Tools ---------------------------------------------------------------
$sdk      = Join-Path $env:LOCALAPPDATA 'Android\Sdk'
$btDir    = Get-ChildItem (Join-Path $sdk 'build-tools') -Directory |
            Sort-Object { [version]$_.Name } | Select-Object -Last 1
if (-not $btDir) { Fail "No Android build-tools found in $sdk" }
$zipalign  = Join-Path $btDir.FullName 'zipalign.exe'
# Call apksigner.jar with the JDK on PATH: the .bat wrapper may pick an old Java
# that cannot read JDK 21's PKCS12 keystore.
$apksignerJar = Join-Path $btDir.FullName 'lib\apksigner.jar'
function apksigner { & java -jar $apksignerJar @args }
$adb       = Join-Path $sdk 'platform-tools\adb.exe'
$apktool   = Join-Path $root '.tools\apktool_3.0.3.jar'
$keytool   = (Get-Command keytool -ErrorAction SilentlyContinue).Source
if (-not $keytool) { $keytool = 'C:\Program Files\Java\jdk-21\bin\keytool.exe' }
if (-not (Test-Path $apktool)) { Fail "apktool not found: $apktool" }

$ks     = Join-Path $root 'todo-release.jks'
$ksPass = Join-Path $root 'keystore.pass'
$alias  = 'todo'

# --- Keystore (first run only) --------------------------------------------
if (-not (Test-Path $ks)) {
    Step "Creating signing keystore $ks"
    $bytes = New-Object byte[] 24
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    $pw = [Convert]::ToBase64String($bytes) -replace '[+/=]', 'x'
    [System.IO.File]::WriteAllText($ksPass, $pw)
    & $keytool -genkeypair -keystore $ks -storetype PKCS12 -alias $alias `
        -keyalg RSA -keysize 4096 -validity 36500 `
        -storepass:file $ksPass -dname "CN=Todo Selfhost"
    if ($LASTEXITCODE -ne 0) { Fail "keytool failed" }
    Write-Host "Keystore created. BACK UP todo-release.jks and keystore.pass!" -ForegroundColor Yellow
}
if (-not (Test-Path $ksPass)) { Fail "Missing $ksPass for existing keystore" }

New-Item -ItemType Directory -Force (Join-Path $root 'dist') | Out-Null
$unsigned = Join-Path $root 'dist\todo-unsigned.apk'
$aligned  = Join-Path $root 'dist\todo-aligned.apk'
$final    = Join-Path $root $Out

# --- Build -------------------------------------------------------------------
Step "apktool b"
$force = @(); if ($Clean) { $force = @('-f') }
& java -jar $apktool b @force $app -o $unsigned
if ($LASTEXITCODE -ne 0) { Fail "apktool build failed" }

Step "zipalign ($($btDir.Name))"
& $zipalign -p -f 4 $unsigned $aligned
if ($LASTEXITCODE -ne 0) { Fail "zipalign failed" }

Step "apksigner sign"
apksigner sign --ks $ks --ks-key-alias $alias --ks-pass "file:$ksPass" --out $final $aligned
if ($LASTEXITCODE -ne 0) { Fail "apksigner sign failed" }

Step "apksigner verify"
apksigner verify --print-certs $final
if ($LASTEXITCODE -ne 0) { Fail "apksigner verify failed" }

Remove-Item $unsigned, $aligned -ErrorAction SilentlyContinue
Write-Host "Built: $final" -ForegroundColor Green

# --- Install -----------------------------------------------------------------
if ($Install) {
    Step "adb install"
    & $adb install -r $final
    if ($LASTEXITCODE -ne 0) {
        Fail "adb install failed (signed with another key? adb uninstall com.harteex.todos, then retry)"
    }
}
