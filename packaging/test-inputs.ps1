[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PublishDirectory,
    [Parameter(Mandatory)][string]$ComfortDll,
    [Parameter(Mandatory)][string]$X86Binary,
    [string]$VcRuntimeDirectory
)

$ErrorActionPreference = 'Stop'
$publish = (Resolve-Path -LiteralPath $PublishDirectory).Path
$comfort = (Resolve-Path -LiteralPath $ComfortDll).Path
$x86 = (Resolve-Path -LiteralPath $X86Binary).Path
$script = Join-Path $PSScriptRoot 'build-installer.ps1'
$shell = (Get-Process -Id $PID).Path
$root = (New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) "Parallax-inputs-$([guid]::NewGuid())")).FullName
try {
    function Assert-Rejected([string]$InputFolder, [string]$Dll, [string]$Expected) {
        $arguments = @('-NoProfile', '-File', $script, '-PublishDirectory', $InputFolder, '-ComfortDll', $Dll,
            '-CacheDirectory', (Join-Path $root 'cache'), '-OutputDirectory', (Join-Path $root 'output'))
        if ($VcRuntimeDirectory) { $arguments += @('-VcRuntimeDirectory', $VcRuntimeDirectory) }
        $messages = & $shell @arguments 2>&1
        if ($LASTEXITCODE -eq 0 -or ($messages | Out-String) -notmatch $Expected) {
            throw "Expected rejection matching '$Expected'. Output: $messages"
        }
        "PASS $Expected"
    }
    $inputFolder = (New-Item -ItemType Directory -Path (Join-Path $root 'incomplete')).FullName
    Assert-Rejected $inputFolder $comfort 'Missing ParallaxPlayer.runtimeconfig.json'
    $config = Join-Path $inputFolder 'ParallaxPlayer.runtimeconfig.json'
    '{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}' |
        Set-Content -LiteralPath $config -Encoding utf8
    Assert-Rejected $inputFolder $comfort 'Expected a self-contained net10.0 publish'
    Copy-Item -LiteralPath (Join-Path $publish 'ParallaxPlayer.runtimeconfig.json') -Destination $config -Force
    Assert-Rejected $inputFolder $comfort 'Missing or empty publish file'
    Assert-Rejected $publish $x86 'Expected an x64 Windows binary'
    $runtime = 'microsoft.netcore.app.runtime.win-x64'
    $fakePackageFolder = (New-Item -ItemType Directory -Force -Path (Join-Path $root "nuget/$runtime/10.0.15")).FullName
    Set-Content -LiteralPath (Join-Path $fakePackageFolder "$runtime.10.0.15.nupkg") -Value 'not the pinned archive'
    $previousPackages = $env:NUGET_PACKAGES
    try {
        $env:NUGET_PACKAGES = Join-Path $root 'nuget'
        Assert-Rejected $publish $comfort 'NuGet archive SHA-256 mismatch'
    } finally {
        $env:NUGET_PACKAGES = $previousPackages
    }
    $existing = Join-Path $root 'output/ParallaxPlayer-0.1.0-win-x64-setup.exe'
    Set-Content -LiteralPath $existing -Value 'fixture artifact'
    Set-Content -LiteralPath "$existing.sha256" -Value 'fixture checksum'
    $oldArtifact = (Get-FileHash -LiteralPath $existing).Hash
    $oldChecksum = (Get-FileHash -LiteralPath "$existing.sha256").Hash
    Assert-Rejected $publish $comfort 'Artifact already exists'
    if ((Get-FileHash -LiteralPath $existing).Hash -ne $oldArtifact -or
        (Get-FileHash -LiteralPath "$existing.sha256").Hash -ne $oldChecksum) {
        throw 'An existing artifact or its checksum was modified.'
    }
} finally {
    $resolved = (Resolve-Path -LiteralPath $root).Path
    $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
    if ($resolved.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -and
        (Split-Path -Leaf $resolved) -match '^Parallax-inputs-[0-9a-f-]{36}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
