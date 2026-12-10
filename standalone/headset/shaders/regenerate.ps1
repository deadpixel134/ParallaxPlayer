param(
    [Parameter(Mandatory)][string]$SpirvCross,
    [string]$Sdk=$env:ANDROID_HOME
)
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/../..").Path
$temp=Join-Path $root '.work/headset/shader-build'
New-Item -ItemType Directory -Force $temp | Out-Null
$env:TEMP=$env:TMP=$env:TMPDIR=$temp
$glslc=Join-Path $Sdk 'ndk/27.2.12479018/shader-tools/windows-x86_64/glslc.exe'
$source=Join-Path $root '../comfort/gpu/warp.hlsl'
foreach ($pass in @('Prepare','Match','Global')) {
    $define=@{Prepare='PREP';Match='MATCH';Global='GLOBAL'}[$pass]
    $spv=Join-Path $temp "$pass.spv"
    & $glslc -x hlsl -fshader-stage=compute "-fentry-point=$pass" "-D$define" $source -o $spv
    if($LASTEXITCODE){throw "$pass HLSL compilation failed"}
    $glsl=& $SpirvCross $spv --es --version 310 --combined-samplers-inherit-bindings
    if($LASTEXITCODE){throw "$pass GLSL generation failed"}
    # GLES 3.1 storage images support RGBA32F. Only the first two channels hold luminance.
    $text=($glsl -join "`n").Replace('binding = 0, rg32f','binding = 0, rgba32f').TrimEnd()+"`n"
    [IO.File]::WriteAllText((Join-Path $PSScriptRoot "$pass.comp"),$text)
}
