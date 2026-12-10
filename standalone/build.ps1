param(
    [string]$Sdk=$env:ANDROID_HOME,
    [string]$Dotnet='dotnet',
    [string]$StereoKit,
    [string]$KeyStore="$env:USERPROFILE/.android/debug.keystore"
)
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
if (!$Sdk) {throw 'Set ANDROID_HOME or supply -Sdk.'}
if (!(Test-Path -LiteralPath $KeyStore)) {throw 'Supply the existing Android development signing key with -KeyStore.'}
$Sdk=(Resolve-Path $Sdk).Path
$work=Join-Path $PSScriptRoot '.work'
$output=Join-Path $work 'headset'
$native=Join-Path $output 'arm64-v8a'
New-Item -ItemType Directory -Force $native | Out-Null
$temp=Join-Path $output 'tmp'
New-Item -ItemType Directory -Force $temp | Out-Null
$env:TEMP=$env:TMP=$env:TMPDIR=$temp
$env:ANDROID_HOME=$Sdk
$env:ANDROID_USER_HOME="$work/android-home"
$env:JAVA_TOOL_OPTIONS="-Djava.io.tmpdir=`"$temp`" -Duser.home=`"$work`""
if (!$env:DOTNET_CLI_HOME) {$env:DOTNET_CLI_HOME=$work}
if (!$env:NUGET_PACKAGES) {$env:NUGET_PACKAGES="$work/nuget"}
function Check {if ($LASTEXITCODE) {throw "Build command failed ($LASTEXITCODE)"}}
if (!$StereoKit) {
    $StereoKit=Join-Path $env:NUGET_PACKAGES 'stereokit/0.3.11'
    if (!(Test-Path -LiteralPath $StereoKit)) {
        & $Dotnet restore headset/Headset.csproj "-p:AndroidSdkDirectory=$Sdk"
        Check
    }
}
$aar=Join-Path $output 'libmpv-1.1.0.aar'
if (!(Test-Path $aar)) {
    curl.exe -fsSL https://repo.maven.apache.org/maven2/dev/jdtech/mpv/libmpv/1.1.0/libmpv-1.1.0.aar -o $aar
    Check
}
if ((Get-FileHash $aar).Hash -ne '20FD972E70D8E73BF8900D911F3AE0EEAE354606BAEB0FE58CAA1A6380E196AA') {throw 'Unexpected libmpv checksum'}
tar -xf $aar -C $output jni/arm64-v8a
Check
Copy-Item "$output/jni/arm64-v8a/*.so" $native -Exclude libplayer.so
# Replace the FFmpeg libraries together so codec IDs and container mappings agree.
$codecs=Join-Path $PSScriptRoot 'codecs'
foreach ($entry in Get-Content -LiteralPath "$codecs/SHA256SUMS") {
    if ($entry -notmatch '^([a-fA-F0-9]{64})  (lib[a-z0-9_]+\.so)$') {throw "Invalid codec checksum entry"}
    $digest=$Matches[1]
    $library=Join-Path "$codecs/arm64-v8a" $Matches[2]
    if ((Get-FileHash -LiteralPath $library).Hash -ne $digest) {throw "Unexpected checksum for $library"}
    Copy-Item -LiteralPath $library -Destination $native
}
Copy-Item "$StereoKit/runtimes/android-arm64/native/libStereoKitC.so","$StereoKit/android_openxr_loaders/standard/arm64/libopenxr_loader.so" $native
& "$StereoKit/tools/skshaderc/win32_x64/skshaderc.exe" -e -t e -i "$StereoKit/tools/include" -o "$output/" ../player/Assets/video.hlsl
Check
$header=foreach ($name in 'Prepare','Match','Global') {
    $shader=Get-Content -Raw -Encoding utf8 "headset/shaders/$name.comp"
    "static constexpr char ${name}[] = R`"SHADER($shader)SHADER`";"
}
Set-Content -LiteralPath "$output/shader_sources.h" -Value $header -Encoding utf8
$compiler="$Sdk/ndk/27.2.12479018/toolchains/llvm/prebuilt/windows-x86_64/bin/clang++.exe"
& $compiler --target=aarch64-linux-android29 -std=c++17 -shared -fPIC -O2 -static-libstdc++ '-Wl,--no-undefined' '-Wl,-z,max-page-size=16384' "-I$output" headset/render.cpp "-L$native" -lmpv -lavcodec -lEGL -lGLESv3 -ldl -llog -o "$native/libheadset.so"
Check
& $Dotnet build headset/Headset.csproj -c Release "-p:AndroidSdkDirectory=$Sdk" "-p:JavaSdkDirectory=$env:JAVA_HOME" -p:AndroidKeyStore=true "-p:AndroidSigningKeyStore=$KeyStore" -p:AndroidSigningKeyAlias=androiddebugkey -p:AndroidSigningKeyPass=android -p:AndroidSigningStorePass=android
Check
$apk=Get-Item 'headset/bin/Release/net10.0-android/android-arm64/dev.parallax.player-Signed.apk'
& "$Sdk/build-tools/36.0.0/apksigner.bat" verify $apk.FullName
Check
Copy-Item $apk.FullName ParallaxPlayer-standalone.apk -Force
