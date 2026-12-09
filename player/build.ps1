param([switch]$SelfContained = $true, [string]$Output = (Join-Path $PSScriptRoot 'artifacts/player'))
$ErrorActionPreference = 'Stop'
$deps = Join-Path $PSScriptRoot '.deps'
New-Item -ItemType Directory -Force -Path $deps | Out-Null
function Get-Verified($url, $file, $sha) {
    if ((Test-Path -LiteralPath $file) -and (Get-FileHash -LiteralPath $file).Hash -eq $sha) { return }
    curl.exe --fail --location --retry 3 --output "$file.tmp" $url
    if ($LASTEXITCODE -ne 0 -or (Get-FileHash -LiteralPath "$file.tmp").Hash -ne $sha) { throw "Download or digest failed for $url" }
    Move-Item -LiteralPath "$file.tmp" -Destination $file -Force
}
$mpv = Join-Path $deps 'mpv.7z'
Get-Verified 'https://github.com/shinchiro/mpv-winbuild-cmake/releases/download/20261208/mpv-dev-x86_64-20261208-git-afd386480c.7z' $mpv 'd538b2fa4cb23cccbc8cacba2971c6d44ce3b04087503a72ea9eaf3a8fec256d'
$extractPackage = Join-Path $deps '7zip.25.1.0.zip'
Get-Verified 'https://api.nuget.org/v3-flatcontainer/7-zip.commandline/25.1.0/7-zip.commandline.25.1.0.nupkg' $extractPackage 'ff4901e41cecf902c2d49b06cc836a2cb170d09ab934dc9e5d2fc5bfed7878a9'
Expand-Archive -LiteralPath $extractPackage -DestinationPath (Join-Path $deps 'extractor') -Force
$unpack = Join-Path $deps 'extractor/tools/x64/7za.exe'
& $unpack e -y "-o$deps" $mpv libmpv-2.dll
if ($LASTEXITCODE) { throw 'Could not unpack libmpv' }
$project = Join-Path $PSScriptRoot 'ParallaxPlayer.csproj'
& dotnet restore $project --locked-mode -p:SelfContained=$($SelfContained.IsPresent.ToString().ToLowerInvariant())
if ($LASTEXITCODE) { throw 'Restore failed' }
& dotnet publish $project -c Release --no-restore --self-contained $($SelfContained.IsPresent.ToString().ToLowerInvariant()) -o $Output
if ($LASTEXITCODE) { throw 'Publish failed' }
Get-Item (Join-Path $Output 'ParallaxPlayer.exe')
