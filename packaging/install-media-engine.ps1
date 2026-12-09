# Runs under Windows PowerShell 5.1 from the installer's private scratch directory.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$InstallDirectory)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

function Get-Sha256([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '')
    } finally {
        $sha.Dispose()
        $stream.Dispose()
    }
}
function Receive-VerifiedFile([string]$Url, [string]$Name, [string]$Digest) {
    $path = Join-Path $PSScriptRoot $Name
    Invoke-WebRequest -Uri $Url -UseBasicParsing -OutFile $path -TimeoutSec 180
    if ((Get-Sha256 $path) -ne $Digest) {
        throw "SHA-256 mismatch for $Name."
    }
    return $path
}

try {
    $media = Receive-VerifiedFile 'https://github.com/shinchiro/mpv-winbuild-cmake/releases/download/20261208/mpv-dev-x86_64-20261208-git-afd386480c.7z' 'mpv.7z' 'd538b2fa4cb23cccbc8cacba2971c6d44ce3b04087503a72ea9eaf3a8fec256d'
    $tools = Receive-VerifiedFile 'https://api.nuget.org/v3-flatcontainer/7-zip.commandline/25.1.0/7-zip.commandline.25.1.0.nupkg' 'extractor.zip' 'ff4901e41cecf902c2d49b06cc836a2cb170d09ab934dc9e5d2fc5bfed7878a9'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($tools)
    $extractor = Join-Path $PSScriptRoot '7za.exe'
    try {
        [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('tools/x64/7za.exe'), $extractor)
    } finally {
        $zip.Dispose()
    }
    & $extractor e -y "-o$PSScriptRoot" $media 'libmpv-2.dll'
    if ($LASTEXITCODE -ne 0) { throw 'Media engine extraction failed.' }
    $engine = Join-Path $PSScriptRoot 'libmpv-2.dll'
    if ((Get-Sha256 $engine) -ne '514c4f764d24c5c9633b8a90300c29da00e14aa4ecf19cce54decb2c7ff5326e') {
        throw 'Media engine integrity check failed.'
    }
    [IO.File]::Move($engine, (Join-Path $InstallDirectory 'libmpv-2.dll'))
} catch {
    Write-Error $_ -ErrorAction Continue
    exit 1
}
