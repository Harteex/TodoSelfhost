<#
.SYNOPSIS
  Compile the Java helper classes in patches-src/src to smali (smali_classes3/com/harteex/todos/).
.DESCRIPTION
  javac (Java 8 bytecode, against android.jar + compile-only stubs of app classes in patches-src/stubs)
  -> d8 -> smali (apktool decoding a zip with just classes.dex). Run it after changing anything in
  patches-src/src (scripts\setup.ps1 runs it once). Writes into app\ if it exists, else the repo root.
#>
# 'Continue': in PowerShell 5.1 stderr output of native tools (javac/d8 warnings) would otherwise abort the
# script; failures are detected by exit code instead (Invoke-Checked).
$ErrorActionPreference = 'Continue'
$root = Split-Path $PSScriptRoot -Parent
$src = Join-Path $root 'patches-src'
$out = Join-Path $src 'build'
$sdk = Join-Path $env:LOCALAPPDATA 'Android\Sdk'
$androidJar = Join-Path $sdk 'platforms\android-28\android.jar'
$d8Jar = Join-Path $sdk 'build-tools\28.0.3\lib\d8.jar'
$apktool = Join-Path $root '.tools\apktool_3.0.3.jar'
$app = if (Test-Path (Join-Path $root 'app\apktool.yml')) { Join-Path $root 'app' } else { $root }
$target = Join-Path $app 'smali_classes3\com\harteex\todos'

function Invoke-Checked([string]$what, [scriptblock]$cmd) {
    & $cmd
    if ($LASTEXITCODE -ne 0) { throw "$what failed ($LASTEXITCODE)" }
}

Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force "$out\stubs", "$out\classes", "$out\dex" | Out-Null

$stubs = Get-ChildItem "$src\stubs" -Recurse -Filter *.java | ForEach-Object FullName
$sources = Get-ChildItem "$src\src" -Recurse -Filter *.java | ForEach-Object FullName

# javac gets its arguments from a file: PowerShell 5.1 mangles some native arguments (":" and ";").
function Invoke-Javac([string]$what, [string]$classpath, [string]$dest, [string[]]$files) {
    $argFile = Join-Path $out "$what.args"
    $lines = @('--release', '8', '-Xlint:-options', '-cp', "`"$($classpath -replace '\\','/')`"", '-d', "`"$($dest -replace '\\','/')`"") +
        ($files | ForEach-Object { "`"$($_ -replace '\\','/')`"" })
    [System.IO.File]::WriteAllLines($argFile, $lines)
    Invoke-Checked "javac $what" { javac "@$argFile" }
}
Invoke-Javac 'stubs' $androidJar "$out\stubs" $stubs
Invoke-Javac 'src' "$androidJar;$out\stubs" "$out\classes" $sources
$classes = Get-ChildItem "$out\classes" -Recurse -Filter *.class | ForEach-Object FullName
Invoke-Checked 'd8' { java -cp $d8Jar com.android.tools.r8.D8 --release --min-api 26 --lib $androidJar --output "$out\dex" @classes }

# dex -> smali: apktool decodes a zip that only contains classes.dex (-r: no resources).
Compress-Archive -Path "$out\dex\classes.dex" -DestinationPath "$out\only-dex.zip" -Force
Invoke-Checked 'apktool (baksmali)' { java -jar $apktool d -f -r -o "$out\decoded" "$out\only-dex.zip" }

Remove-Item -Recurse -Force $target -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $target | Out-Null
Copy-Item "$out\decoded\smali\com\harteex\todos\*.smali" $target
Get-ChildItem $target | ForEach-Object { "  -> smali_classes3/com/harteex/todos/$($_.Name)" }
