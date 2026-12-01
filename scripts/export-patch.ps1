<#
.SYNOPSIS
  Write patches\app.patch: the changes to the decoded app, without the generated com/harteex smali
  (scripts\build-java-patches.ps1 makes that from patches-src).
.DESCRIPTION
  With app\ (made by scripts\setup.ps1): everything in app\ (also uncommitted and new files) against its
  "baseline" tag. Without app\, in a repo that has the decoded app at its root: HEAD against -Baseline
  (default: the commit with the plain decode).
#>
param(
    [string]$Baseline = '11120a1',
    [string]$Out
)

$ErrorActionPreference = 'Continue'
$root = Split-Path $PSScriptRoot -Parent
$app = Join-Path $root 'app'
$out = if ($Out) { [IO.Path]::GetFullPath($Out) } else { Join-Path $root 'patches\app.patch' }
$paths = @('AndroidManifest.xml', 'apktool.yml', 'assets', 'lib', 'original', 'res', 'smali', 'smali_classes2',
    'smali_classes3', 'unknown', ':(exclude)smali_classes3/com/harteex')

function Fail($msg) { Write-Host "ERROR: $msg" -ForegroundColor Red; exit 1 }

New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null
# --output: PowerShell 5.1 redirection would re-encode the patch (UTF-16, CRLF smali lines).
if (Test-Path (Join-Path $app '.git')) {
    & git -C $app add -A
    if ($LASTEXITCODE -ne 0) { Fail "git add failed" }
    & git -C $app diff --cached --binary --output=$out baseline -- @paths
} else {
    $dirty = & git -C $root status --porcelain -- @paths
    if ($dirty) { Write-Host "WARNING: uncommitted app changes are not exported (only HEAD is)" -ForegroundColor Yellow }
    & git -C $root diff --binary --output=$out $Baseline HEAD -- @paths
}
if ($LASTEXITCODE -ne 0) { Fail "git diff failed" }
$files = (Select-String -Path $out -Pattern '^diff --git ' -SimpleMatch:$false).Count
Write-Host "Wrote $out ($files files)" -ForegroundColor Green
