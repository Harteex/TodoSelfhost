<#
.SYNOPSIS
  Decode the original To Do APK into app\ and apply the patches.
.DESCRIPTION
  1. checks the APK (Microsoft To Do 2.178.1030.02, arm64-v8a) by SHA-256,
  2. downloads apktool 3.0.3 into .tools\ if it isn't there,
  3. decodes the APK into app\ and makes app\ its own git repo: commit "Baseline", tag "baseline",
  4. applies patches\app.patch, compiles patches-src (scripts\build-java-patches.ps1), commits "Patches".
  Then build with .\build.ps1. To change the patches: edit app\, then .\scripts\export-patch.ps1.
.EXAMPLE
  .\scripts\setup.ps1 -Apk C:\Downloads\Microsoft-To-Do-Lists-Tasks-2.178.1030.02-arm64-v8a.apk
  .\scripts\setup.ps1 -Apk ... -Force   # delete app\ first (local changes in it are lost)
#>
param(
    [Parameter(Mandatory = $true)][string]$Apk,
    [switch]$Force
)

$ErrorActionPreference = 'Continue'
$root = Split-Path $PSScriptRoot -Parent
$app = Join-Path $root 'app'
$patch = Join-Path $root 'patches\app.patch'
$apktool = Join-Path $root '.tools\apktool_3.0.3.jar'

$apkSha256 = 'fc1a794f4f196f07b78c97cb33e2f249898fd2eea84dfe27f0abf870bfed1c36'
$apktoolUrl = 'https://github.com/iBotPeaches/Apktool/releases/download/v3.0.3/apktool_3.0.3.jar'
$apktoolSha256 = 'dbf930b076c6b9be08d57c449cacefc3bdd6b71ebd59b3066fc0e1f5b14f9423'

function Fail($msg) { Write-Host "ERROR: $msg" -ForegroundColor Red; exit 1 }
function Step($msg) { Write-Host "==> $msg" -ForegroundColor Cyan }
function Sha256($path) { (Get-FileHash -Algorithm SHA256 $path).Hash.ToLowerInvariant() }
function Invoke-AppGit { & git -C $app @args; if ($LASTEXITCODE -ne 0) { Fail "git $($args -join ' ') failed" } }

if (-not (Get-Command java -ErrorAction SilentlyContinue)) { Fail "java not on PATH (JDK 17+ needed)" }
if (-not (Get-Command git -ErrorAction SilentlyContinue)) { Fail "git not on PATH" }
if (-not (Test-Path $Apk)) { Fail "APK not found: $Apk" }
if (-not (Test-Path $patch)) { Fail "missing $patch" }

Step "Checking the APK"
if ((Sha256 $Apk) -ne $apkSha256) {
    Fail "unexpected SHA-256. The patches are for Microsoft To Do 2.178.1030.02 (arm64-v8a), SHA-256 $apkSha256"
}

if (-not (Test-Path $apktool)) {
    Step "Downloading apktool 3.0.3"
    New-Item -ItemType Directory -Force (Split-Path $apktool) | Out-Null
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -UseBasicParsing -Uri $apktoolUrl -OutFile $apktool
    if ((Sha256 $apktool) -ne $apktoolSha256) { Remove-Item $apktool; Fail "apktool download has the wrong SHA-256" }
}

if (Test-Path $app) {
    if (-not $Force) { Fail "app\ already exists (use -Force to delete it and start over)" }
    Step "Deleting app\"
    Remove-Item -Recurse -Force $app
}

Step "Decoding the APK into app\"
& java -jar $apktool d -o $app $Apk
if ($LASTEXITCODE -ne 0) { Fail "apktool decode failed" }

Step "Baseline commit"
& git init -q $app
if ($LASTEXITCODE -ne 0) { Fail "git init failed" }
Invoke-AppGit config core.longpaths true
Invoke-AppGit config core.autocrlf false
Invoke-AppGit config user.name 'setup'
Invoke-AppGit config user.email 'setup@localhost'
# apktool's build cache (not the unknown/META-INF/.../build/ dir of the APK)
Add-Content -Encoding ascii (Join-Path $app '.git\info\exclude') "/build/`r`n/dist/"
Invoke-AppGit add -A
Invoke-AppGit commit -q -m 'Baseline: apktool 3.0.3 decode of Microsoft To Do 2.178.1030.02'
Invoke-AppGit tag baseline

Step "Applying patches\app.patch"
Invoke-AppGit apply --whitespace=nowarn $patch

Step "Compiling patches-src"
& (Join-Path $PSScriptRoot 'build-java-patches.ps1')
if (-not $?) { Fail "build-java-patches.ps1 failed" }

Invoke-AppGit add -A
Invoke-AppGit commit -q -m 'Patches'
Write-Host "Done. Build the APK with .\build.ps1 (-Install to install it with adb)." -ForegroundColor Green
