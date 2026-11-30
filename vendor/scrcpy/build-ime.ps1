param([Parameter(Mandatory=$true)][string]$Source)
# Requires Git, JDK 17, Android platform 36 and build-tools 36.0.0.
$ErrorActionPreference = 'Stop'
function Check { if ($LASTEXITCODE) { throw "Build command failed ($LASTEXITCODE)" } }
$Source = (Resolve-Path -LiteralPath $Source).Path
$rev = '2926c06c5dc3064ae6d8db706f1a98a37cfcf3f0'
$work = Join-Path ([IO.Path]::GetTempPath()) ('transmit-ime-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $work | Out-Null
$patch = Join-Path $PSScriptRoot 'ime.patch'
$output = Join-Path $PSScriptRoot 'ime-server.jar'
Push-Location $work
try {
    git -C $Source archive -o "$work/source.tar" $rev server; Check
    tar -xf source.tar; Check
    git apply --no-index --ignore-space-change $patch; Check
    $base = "$work\server\src\main"
    $platform = "$env:ANDROID_HOME/platforms/android-36"
    $bt = "$env:ANDROID_HOME/build-tools/36.0.0"
    New-Item -ItemType Directory gen,classes | Out-Null
    foreach ($aidl in 'android/content/IOnPrimaryClipChangedListener','android/view/IDisplayWindowListener') {
        & "$bt/aidl.exe" "-o$work/gen" "-I$base\aidl" "-p$platform/framework.aidl" (Join-Path "$base\aidl" ($aidl.Replace('/','\') + '.aidl')); Check
    }
    'package com.genymobile.scrcpy; public final class BuildConfig { public static final boolean DEBUG=false; public static final String VERSION_NAME="4.1"; }' | Set-Content gen/BuildConfig.java -Encoding ascii
    $java = @(Get-ChildItem "$base/java","$work/gen" -Recurse -Filter *.java | ForEach-Object { '"' + $_.FullName.Replace('\','/') + '"' })
    [IO.File]::WriteAllLines("$work/sources.txt", [string[]]$java, [Text.UTF8Encoding]::new($false))
    & javac '-J-Dfile.encoding=UTF-8' -encoding UTF-8 -source 8 -target 8 -bootclasspath "$platform/android.jar" -cp "$bt/core-lambda-stubs.jar" -d classes '@sources.txt'; Check
    & jar cf compiled.jar -C classes .; Check
    & "$bt/d8.bat" --lib "$platform/android.jar" --min-api 21 --output result.zip compiled.jar; Check
    Copy-Item result.zip $output -Force
} finally {
    Pop-Location
    if ((Split-Path $work -Leaf) -match '^transmit-ime-[0-9a-f]{32}$' -and (Split-Path $work -Parent) -eq ([IO.Path]::GetTempPath()).TrimEnd('\')) {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
