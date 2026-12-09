[CmdletBinding(DefaultParameterSetName = 'Build')]
param(
    [ValidatePattern('^(0|[1-9]\d{0,4})\.(0|[1-9]\d{0,4})\.(0|[1-9]\d{0,4})$')]
    [string]$Version = '0.1.0',
    [Parameter(Mandatory, ParameterSetName = 'Publish')][string]$PublishDirectory,
    [Parameter(Mandatory, ParameterSetName = 'Publish')][string]$ComfortDll,
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'artifacts'),
    [string]$CacheDirectory = (Join-Path $PSScriptRoot 'artifacts/cache'),
    [string]$VcRuntimeDirectory,
    [switch]$ReplaceExisting,
    [switch]$Smoke
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64') {
    throw 'Run this build with PowerShell 7 on Windows x64.'
}
if ($Version.Split('.') | Where-Object { [int]$_ -gt 65535 }) {
    throw 'Each installer version component must be at most 65535.'
}

function Invoke-Checked([string]$Program, [string[]]$Arguments) {
    & $Program @Arguments | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "$Program failed with exit code $LASTEXITCODE." }
}

function Get-VerifiedArchive([string]$Url, [string]$Name, [string]$Sha256) {
    $file = Join-Path $cache $Name
    if ((Test-Path -LiteralPath $file) -and (Get-FileHash -LiteralPath $file).Hash -eq $Sha256) {
        return $file
    }
    $download = "$file.$([guid]::NewGuid().ToString('N')).download"
    try {
        Invoke-Checked curl.exe @('--fail', '--location', '--retry', '2', '--output', $download, $Url)
        if ((Get-FileHash -LiteralPath $download).Hash -ne $Sha256) {
            throw "SHA-256 verification failed for $Url"
        }
        Move-Item -LiteralPath $download -Destination $file -Force
    } finally {
        if (Test-Path -LiteralPath $download) { Remove-Item -LiteralPath $download }
    }
    return $file
}

function Get-NativeImports([string]$Path) {
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($Path))
    try {
        if ($reader.ReadUInt16() -ne 0x5a4d) { throw "Not a Windows PE executable: $Path" }
        $reader.BaseStream.Position = 60
        $pe = $reader.ReadUInt32()
        $reader.BaseStream.Position = $pe
        if ($reader.ReadUInt32() -ne 0x4550) { throw "Invalid Windows PE signature: $Path" }
        if ($reader.ReadUInt16() -ne 0x8664) { throw "Expected an x64 Windows binary: $Path" }
        $sections = $reader.ReadUInt16()
        $reader.BaseStream.Position = $pe + 20
        $optionalSize = $reader.ReadUInt16()
        $reader.BaseStream.Position = $pe + 24
        if ($reader.ReadUInt16() -ne 0x20b -or $optionalSize -lt 128) {
            throw "Expected a PE32+ optional header: $Path"
        }
        $reader.BaseStream.Position = $pe + 24 + 120
        $imports = $reader.ReadUInt32()
        $importSize = $reader.ReadUInt32()
        if (!$imports -or $importSize -lt 20) { return }
        $sectionMap = for ($i = 0; $i -lt $sections; $i++) {
            $reader.BaseStream.Position = $pe + 24 + $optionalSize + 40 * $i + 12
            [pscustomobject]@{
                Rva = $reader.ReadUInt32()
                Size = $reader.ReadUInt32()
                Offset = $reader.ReadUInt32()
            }
        }
        function Get-FileOffset([uint32]$Rva) {
            foreach ($section in $sectionMap) {
                if ($Rva -ge $section.Rva -and $Rva -lt ($section.Rva + $section.Size)) {
                    return $section.Offset + ($Rva - $section.Rva)
                }
            }
            throw "Import address is outside the PE section table: $Path"
        }
        $table = Get-FileOffset $imports
        for ($i = 0; $i -lt [Math]::Floor($importSize / 20); $i++) {
            $reader.BaseStream.Position = $table + 20 * $i + 12
            $name = $reader.ReadUInt32()
            if (!$name) { break }
            $reader.BaseStream.Position = Get-FileOffset $name
            $value = [Text.StringBuilder]::new()
            while (($byte = $reader.ReadByte()) -ne 0) { $null = $value.Append([char]$byte) }
            $value.ToString()
        }
    } finally {
        $reader.Dispose()
    }
}

function Copy-NuGetNotices([string]$Id, [string]$PackageVersion, [string]$Sha256, [string]$Destination,
    [string]$RequiredNotice = 'THIRD-PARTY-NOTICES.TXT') {
    $name = "$Id.$PackageVersion.nupkg"
    $archive = Join-Path $nugetRoot "$Id/$PackageVersion/$name"
    if (!(Test-Path -LiteralPath $archive -PathType Leaf)) {
        $archive = Get-VerifiedArchive "https://api.nuget.org/v3-flatcontainer/$Id/$PackageVersion/$name" $name $Sha256
    }
    if ((Get-FileHash -LiteralPath $archive).Hash -ne $Sha256) {
        throw "NuGet archive SHA-256 mismatch: $archive"
    }
    $package = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        $notice = $package.GetEntry($RequiredNotice)
        if (!$notice) { throw "Missing $RequiredNotice in $Id $PackageVersion." }
        foreach ($entry in @($package.GetEntry('LICENSE.TXT'), $notice)) {
            if ($entry) {
                $target = Join-Path $Destination "$Id-$PackageVersion-$($entry.Name)"
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $true)
            }
        }
    } finally {
        $package.Dispose()
    }
}

$output = (New-Item -ItemType Directory -Force -Path $OutputDirectory).FullName
$kind = if ($Smoke) { '-smoke' } else { '' }
$artifactName = "ParallaxPlayer-$Version-win-x64$kind-setup.exe"
$artifact = Join-Path $output $artifactName
$checksum = "$artifact.sha256"
foreach ($path in $artifact, $checksum) {
    $existing = Get-Item -LiteralPath $path -ErrorAction SilentlyContinue
    if ($existing -and (!$ReplaceExisting -or $existing.PSIsContainer -or
        ($existing.Attributes -band [IO.FileAttributes]::ReparsePoint))) {
        throw "Artifact already exists: $path. Use another output folder or -ReplaceExisting for a regular file."
    }
}
# CreateNew reserves this version within the output directory, including when builds finish concurrently.
$buildLock = [IO.File]::Open("$artifact.building", 'CreateNew', 'ReadWrite', 'None')
$work = $null
try {
$cache = (New-Item -ItemType Directory -Force -Path $CacheDirectory).FullName
$work = (New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) "Parallax-package-$([guid]::NewGuid())")).FullName
    $nugetLine = (& dotnet nuget locals global-packages --list | Select-Object -Last 1)
    if ($LASTEXITCODE -ne 0 -or $nugetLine -notmatch '^[^:]+: (.+)$') {
        throw 'The .NET 10 SDK is required on the packaging machine.'
    }
    $nugetRoot = $Matches[1]
    $buildInfo = [ordered]@{
        mode = $PSCmdlet.ParameterSetName
        version = $Version
        compiler = 'NSIS 3.11'
    }

    if ($PSCmdlet.ParameterSetName -eq 'Build') {
        $project = Split-Path -Parent $PSScriptRoot
        $buildPlayer = Join-Path $project 'player/build.ps1'
        $comfortSource = Join-Path $project 'comfort'
        if (!(Test-Path -LiteralPath $buildPlayer) -or !(Test-Path -LiteralPath (Join-Path $comfortSource 'CMakeLists.txt'))) {
            throw 'A clean integrated checkout must contain player/build.ps1 and comfort/CMakeLists.txt.'
        }
        $PublishDirectory = Join-Path $work 'publish'
        $gitRoot = & git -C $project rev-parse --show-toplevel 2>$null
        if ($LASTEXITCODE -eq 0) {
            $buildInfo.sourceCommit = & git -C $project rev-parse HEAD
            $buildInfo.sourceTree = & git -C $project rev-parse 'HEAD^{tree}'
            $buildInfo.sourceDirty = [bool](& git -C $project status --porcelain --untracked-files=normal -- .)
        }
        $buildInfo.dotnetSdk = (& dotnet --version | Select-Object -Last 1)
        $buildInfo.cmake = ((& cmake --version | Select-Object -First 1) -replace '^cmake version ', '')
        $buildInfo.msvcToolset = '14.51.36231'
        $previousPathMap = $env:PathMap
        $previousCiBuild = $env:ContinuousIntegrationBuild
        try {
            $env:PathMap = "$project=/_/ParallaxPlayer"
            $env:ContinuousIntegrationBuild = 'true'
            Invoke-Checked (Get-Process -Id $PID).Path @('-NoProfile', '-File', $buildPlayer, '-SelfContained', '-Output', $PublishDirectory)
        } finally {
            $env:PathMap = $previousPathMap
            $env:ContinuousIntegrationBuild = $previousCiBuild
        }
        $comfortBuild = Join-Path $work 'comfort'
        Invoke-Checked cmake @('-S', $comfortSource, '-B', $comfortBuild, '-A', 'x64', '-T', "version=$($buildInfo.msvcToolset)",
            '-DBUILD_SHARED_LIBS=ON', '-DBUILD_TESTING=ON', '-DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded',
            '-DCMAKE_SHARED_LINKER_FLAGS=/Brepro')
        $versionLine = Get-ChildItem -LiteralPath (Join-Path $comfortBuild 'CMakeFiles') -Recurse -Filter CMakeCXXCompiler.cmake |
            Select-String -Pattern '^set\(CMAKE_CXX_COMPILER_VERSION "([^"]+)"\)' | Select-Object -First 1
        if (!$versionLine) { throw 'Could not determine the configured MSVC compiler version.' }
        $buildInfo.msvcCompiler = $versionLine.Matches[0].Groups[1].Value
        Invoke-Checked cmake @('--build', $comfortBuild, '--config', 'Release', '--parallel')
        Invoke-Checked ctest @('--test-dir', $comfortBuild, '--build-config', 'Release', '--output-on-failure', '--no-tests=error')
        $ComfortDll = Join-Path $comfortBuild 'Release/parallax_comfort.dll'
    }

    $publish = (Resolve-Path -LiteralPath $PublishDirectory).Path
    $runtimeConfig = Join-Path $publish 'ParallaxPlayer.runtimeconfig.json'
    if (!(Test-Path -LiteralPath $runtimeConfig -PathType Leaf)) {
        throw 'Missing ParallaxPlayer.runtimeconfig.json. Supply the complete self-contained publish folder.'
    }
    $options = (Get-Content -Raw -LiteralPath $runtimeConfig | ConvertFrom-Json -AsHashtable).runtimeOptions
    $frameworks = @($options['includedFrameworks'] | Where-Object { $_ -and $_['name'] -eq 'Microsoft.NETCore.App' })
    if ($options['tfm'] -ne 'net10.0' -or $frameworks.Count -ne 1 -or
        $frameworks[0].version -notmatch '^10\.0\.\d+$') {
        throw 'Expected a self-contained net10.0 publish. Run player/build.ps1 -SelfContained -Output <folder>.'
    }
    $runtimeVersion = $frameworks[0].version
    if ($runtimeVersion -ne '10.0.15') {
        throw "Runtime $runtimeVersion is not covered by the pinned notice archive. Expected .NET 10.0.15."
    }
    $buildInfo.dotnetRuntime = $runtimeVersion
    $nativeFiles = @('ParallaxPlayer.exe', 'hostfxr.dll', 'hostpolicy.dll', 'coreclr.dll',
        'StereoKitC.dll', 'libmpv-2.dll')
    $requiredFiles = $nativeFiles + @('ParallaxPlayer.dll', 'ParallaxPlayer.deps.json', 'StereoKit.dll',
        'System.Private.CoreLib.dll', 'System.Windows.Forms.dll', 'Assets/video.hlsl.sks')
    foreach ($name in $requiredFiles) {
        $file = Get-Item -LiteralPath (Join-Path $publish $name) -ErrorAction SilentlyContinue
        if (!$file -or $file.PSIsContainer -or !$file.Length) { throw "Missing or empty publish file: $name" }
    }
    if ((Get-FileHash -LiteralPath (Join-Path $publish 'libmpv-2.dll')).Hash -ne
        '514C4F764D24C5C9633B8A90300C29DA00E14AA4ECF19CCE54DECB2C7FF5326E') {
        throw 'Unexpected libmpv-2.dll SHA-256. Update the packaging pin and corresponding-source notices together.'
    }
    $comfort = (Resolve-Path -LiteralPath $ComfortDll).Path
    $imports = @(foreach ($name in $nativeFiles) { Get-NativeImports (Join-Path $publish $name) }
        Get-NativeImports $comfort)
    $vcImports = @($imports | Where-Object { $_ -match '^(msvcp|vcruntime|concrt)\d.*\.dll$' } | Sort-Object -Unique)

    $stage = (New-Item -ItemType Directory -Path (Join-Path $work 'payload')).FullName
    $entries = @(Get-ChildItem -LiteralPath $publish -Recurse -Force)
    if ($entries | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }) {
        throw 'Publish folder contains a symlink or junction. Supply a normal publish folder.'
    }
    foreach ($entry in $entries | Where-Object { !$_.PSIsContainer -and $_.Extension -ne '.pdb' }) {
        $relative = [IO.Path]::GetRelativePath($publish, $entry.FullName)
        if ($relative -match '^(Uninstall\.exe|payload-sha256\.txt|build-info\.json)$') {
            throw "Publish folder contains installer-owned file: $relative"
        }
        $target = Join-Path $stage $relative
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
        Copy-Item -LiteralPath $entry.FullName -Destination $target
    }
    Copy-Item -LiteralPath $comfort -Destination (Join-Path $stage 'parallax_comfort.dll') -Force
    foreach ($name in $vcImports) {
        $target = Join-Path $stage $name
        if (!(Test-Path -LiteralPath $target) -and $VcRuntimeDirectory) {
            $source = Join-Path $VcRuntimeDirectory $name
            if (Test-Path -LiteralPath $source -PathType Leaf) {
                Copy-Item -LiteralPath $source -Destination $target
            }
        }
        if (!(Test-Path -LiteralPath $target -PathType Leaf)) {
            throw "$name is required by a native binary. Rebuild comfort with the static MSVC runtime or supply the VS x64 CRT redist folder with -VcRuntimeDirectory."
        }
        $null = Get-NativeImports $target
    }

    $notices = (New-Item -ItemType Directory -Force -Path (Join-Path $stage 'licenses')).FullName
    Copy-Item -Path (Join-Path $PSScriptRoot 'notices/*') -Destination $notices
    Copy-NuGetNotices 'microsoft.netcore.app.runtime.win-x64' $runtimeVersion '7423F58917342B9E4BF276FB164D5726D2C90FE2FE989C552B9E39056256A035' $notices
    Copy-NuGetNotices 'microsoft.windowsdesktop.app.runtime.win-x64' $runtimeVersion 'A036C174BAC57A716E21DEDCCF96459804E4D8D8C31A08E3A8DE649BF7684497' $notices 'LICENSE'
    Copy-NuGetNotices 'system.drawing.common' '10.0.0' '6459DE4A27C76C38F73BE21BC07492B396290C4BA74DEBBD1E7CFD00F64A380F' $notices
    Copy-NuGetNotices 'microsoft.win32.systemevents' '10.0.0' 'A74ADF701C0CEA991563E1B8F6E8D5707C30160AC4AB8E8518FA4614E8341F9C' $notices

    $loader = @{
        Url = 'https://sdk.lunarg.com/sdk/download/1.4.341.0/windows/VulkanRT-X64-1.4.341.0-Components.zip'
        Name = 'vulkan-1.4.341.0.zip'
        Sha256 = '20571DCC8292B80A47D68BBBFA4094D87044041F50F4E2E1F326A01E3732B226'
    }
    $vulkanArchive = Get-VerifiedArchive @loader
    Expand-Archive -LiteralPath $vulkanArchive -DestinationPath (Join-Path $work 'vulkan')
    $vulkan = Join-Path $work 'vulkan/VulkanRT-X64-1.4.341.0-Components'
    $null = Get-NativeImports (Join-Path $vulkan 'x64/vulkan-1.dll')
    Copy-Item -LiteralPath (Join-Path $vulkan 'x64/vulkan-1.dll') -Destination $stage -Force
    Copy-Item -LiteralPath (Join-Path $vulkan 'VulkanRT-License.txt') -Destination $notices

    $compiler = @{
        Url = 'https://downloads.sourceforge.net/project/nsis/NSIS%203/3.11/nsis-3.11.zip'
        Name = 'nsis-3.11.zip'
        Sha256 = 'C7D27F780DDB6CFFB4730138CD1591E841F4B7EDB155856901CDF5F214394FA1'
    }
    $nsisArchive = Get-VerifiedArchive @compiler
    Expand-Archive -LiteralPath $nsisArchive -DestinationPath (Join-Path $work 'nsis')
    $nsis = Join-Path $work 'nsis/nsis-3.11'
    Copy-Item -LiteralPath (Join-Path $nsis 'COPYING') -Destination (Join-Path $notices 'NSIS-COPYING.txt')
    $buildInfo | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $stage 'build-info.json') -Encoding utf8

    $files = @(Get-ChildItem -LiteralPath $stage -Recurse -File -Force | Sort-Object FullName -CaseSensitive -Culture en-US)
    $files | ForEach-Object {
        $relative = [IO.Path]::GetRelativePath($stage, $_.FullName).Replace('\','/')
        '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName).Hash.ToLowerInvariant(), $relative
    } | Set-Content -LiteralPath (Join-Path $stage 'payload-sha256.txt') -Encoding utf8
    $files += Get-Item -LiteralPath (Join-Path $stage 'payload-sha256.txt')
    $stamp = [datetime]::new(2000, 1, 1, 0, 0, 0, [DateTimeKind]::Utc)
    $fileCommands = foreach ($file in $files) {
        $file.LastWriteTimeUtc = $stamp
        $path = [IO.Path]::GetRelativePath($stage, $file.FullName).Replace('$', '$$')
        'Delete "$INSTDIR\{0}"' -f $path
    }
    $fileManifest = Join-Path $work 'remove-files.nsh'
    Set-Content -LiteralPath $fileManifest -Value $fileCommands -Encoding utf8BOM
    $directoryCommands = Get-ChildItem -LiteralPath $stage -Recurse -Directory -Force |
        Sort-Object { $_.FullName.Length } -Descending | ForEach-Object {
            'RMDir "$INSTDIR\{0}"' -f [IO.Path]::GetRelativePath($stage, $_.FullName).Replace('$', '$$')
        }
    $directoryManifest = Join-Path $work 'remove-directories.nsh'
    Set-Content -LiteralPath $directoryManifest -Value $directoryCommands -Encoding utf8BOM
    # Keep the verified engine in the installed-file manifest, then exclude it from the archive.
    Remove-Item -LiteralPath (Join-Path $stage 'libmpv-2.dll')
    $setup = Join-Path $work $artifactName
    $size = [Math]::Ceiling(($files | Measure-Object -Property Length -Sum).Sum / 1kb)
    $arguments = @('/V3', '/WX', "/DVERSION=$Version", "/DOUTPUT=$setup", "/DPAYLOAD=$stage",
        "/DREMOVE_MANIFEST=$fileManifest", "/DREMOVE_DIRECTORIES=$directoryManifest", "/DSIZE_KB=$size")
    if ($Smoke) { $arguments += '/DSMOKE' }
    Invoke-Checked (Join-Path $nsis 'makensis.exe') ($arguments + (Join-Path $PSScriptRoot 'installer.nsi'))
    $hash = (Get-FileHash -LiteralPath $setup).Hash.ToLowerInvariant()
    [IO.File]::Move($setup, $artifact, $ReplaceExisting.IsPresent)
    "$hash  $artifactName" | Set-Content -LiteralPath (Join-Path $work "$artifactName.sha256") -Encoding ascii
    [IO.File]::Move((Join-Path $work "$artifactName.sha256"), $checksum, $ReplaceExisting.IsPresent)
    Write-Host "$hash  $artifactName"
    Get-Item -LiteralPath $artifact
} finally {
    try {
        if ($work) {
            $resolved = (Resolve-Path -LiteralPath $work).Path
            $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
            if ($resolved.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -and
                (Split-Path -Leaf $resolved) -match '^Parallax-package-[0-9a-f-]{36}$') {
                Remove-Item -LiteralPath $resolved -Recurse -Force
            }
        }
    } finally {
        $buildLock.Dispose()
        Remove-Item -LiteralPath "$artifact.building"
    }
}
