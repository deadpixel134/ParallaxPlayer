[CmdletBinding()]
param(
    [string]$SteamVR = (Join-Path ${env:ProgramFiles(x86)} 'Steam\steamapps\common\SteamVR'),
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(Mandatory)][string]$Player,
    [Parameter(Mandatory)][ValidateSet('HereSphere', 'DeoVR')][string]$Product,
    [Parameter(Mandatory)][string]$Media,
    [string]$ExpectedSha256 = 'c13ed1c648faf2c48fcb1ec7b273ea9198615cb927d860b4e375c6efd73d00e0',
    [ValidateRange(3, 120)][int]$ObserveSeconds = 90,
    [switch]$DesktopOnly,
    [switch]$NullHmd,
    [switch]$CaptureClient
)

$ErrorActionPreference = 'Stop'
$Player = (Resolve-Path -LiteralPath $Player).Path
$Media = (Resolve-Path -LiteralPath $Media).Path
$mediaHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $Media).Hash.ToLowerInvariant()
if ($mediaHash -ne $ExpectedSha256) { throw 'Unexpected media SHA-256.' }
$playerNames = @('HereSphere', 'HereSphere-Win64-Shipping', 'DeoVR')
if (Get-Process -Name $playerNames -ErrorAction SilentlyContinue) {
    throw 'A comparison player is already open.'
}
if ($DesktopOnly -and $NullHmd) { throw 'Choose either desktop fallback or the Null HMD.' }
if ($DesktopOnly -and $Product -ne 'HereSphere') { throw '-DesktopOnly selects the HereSphere -nohmd fallback.' }
if (Test-Path -LiteralPath $OutputDirectory) { throw 'Use a fresh output directory.' }

if (!$NullHmd) {
    $root = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
    $log = Join-Path $root 'engine.log'
    $launch = [Diagnostics.ProcessStartInfo]::new($Player)
    $launch.WorkingDirectory = Split-Path $Player
    $arguments = @($Media)
    if ($Product -eq 'HereSphere') {
        $arguments += @('-windowed', '-ResX=1100', '-ResY=720', '-nosplash', "-UserDir=$root", "-abslog=$log")
        if ($DesktopOnly) { $arguments += '-nohmd' }
    } else {
        $arguments += @('-screen-fullscreen', '0', '-screen-width', '1100', '-screen-height', '720', '-logFile', $log)
    }
    foreach ($argument in $arguments) { $launch.ArgumentList.Add($argument) }
    $app = [Diagnostics.Process]::Start($launch)
    if (!$app) { throw 'Windows did not return an owned app process.' }
    $ownedHandle = $app.SafeHandle
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $shots = 0
    $lastCapture = -1.0
    $recordsFile = Join-Path $root 'samples.jsonl'
    try {
        [pscustomobject]@{ product = $Product; processId = $app.Id; startUtc = $app.StartTime.ToUniversalTime().ToString('o')
            executableSha256 = (Get-FileHash -LiteralPath $Player).Hash; mediaSha256 = $mediaHash
            arguments = $arguments; desktopFallback = ($DesktopOnly -and $Product -eq 'HereSphere')
            activeRuntime = (Get-ItemPropertyValue 'HKLM:\SOFTWARE\Khronos\OpenXR\1' ActiveRuntime -ErrorAction SilentlyContinue) } |
            ConvertTo-Json | Set-Content -LiteralPath (Join-Path $root 'process.json')
        while (!$app.HasExited -and $timer.Elapsed.TotalSeconds -lt $ObserveSeconds) {
            $app.Refresh()
            $hwnd = $app.MainWindowHandle.ToInt64()
            $title = $app.MainWindowTitle
            $elapsed = [math]::Round($timer.Elapsed.TotalSeconds, 3)
            [pscustomobject]@{ elapsedSeconds = $elapsed; title = $title; hwnd = $hwnd } |
                ConvertTo-Json -Compress | Add-Content -LiteralPath $recordsFile
            if ($CaptureClient -and $hwnd -and $title.Trim() -in @('Deo VR', 'HereSphere') -and
                $shots -lt 24 -and $elapsed - $lastCapture -ge 0.5) {
                $shots++
                $lastCapture = $elapsed
                $capture = Join-Path $root ('client-{0:D2}.png' -f $shots)
                & python (Join-Path $PSScriptRoot 'capture-test-window.py') $app.Id $hwnd $capture
                if ($LASTEXITCODE -ne 0) {
                    "Capture failed at $elapsed seconds (exit $LASTEXITCODE)" |
                        Add-Content -LiteralPath (Join-Path $root 'capture-errors.txt')
                }
            }
            Start-Sleep -Milliseconds 200
        }
    } finally {
        if (!$ownedHandle.IsClosed -and !$app.HasExited) {
            if (!$app.CloseMainWindow() -or !$app.WaitForExit(5000)) {
                $app.Kill()
                $null = $app.WaitForExit(2500)
            }
        }
        [pscustomobject]@{ ownedProcessExited = $app.HasExited; exitCode = if ($app.HasExited) { $app.ExitCode } } |
            ConvertTo-Json | Set-Content -LiteralPath (Join-Path $root 'exit.json')
        $app.Dispose()
    }
    return
}
if ($CaptureClient) { throw '-CaptureClient applies to a front-door launch.' }

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
if ([Security.Principal.WindowsPrincipal]::new($identity).IsInRole('Administrator')) {
    throw 'Run from a disposable standard-user profile.'
}
$registries = @('HKCU:\Software\Valve\Steam', 'HKCU:\Software\Deo VR')
if ($registries | Where-Object { Test-Path -LiteralPath $_ }) {
    throw 'This profile has Steam or DeoVR state. Use a fresh test profile.'
}

$SteamVR = (Resolve-Path -LiteralPath $SteamVR).Path
$bin = Join-Path $SteamVR 'bin\win64'
$runtimeNames = @('vrserver', 'vrcompositor', 'vrmonitor', 'vrstartup', 'vrdashboard',
    'vrwebhelper', 'vrprismhost', 'vrserverhelper')
$session = (Get-Process -Id $PID).SessionId
if (Get-Process -Name $runtimeNames -ErrorAction SilentlyContinue) {
    throw 'SteamVR is already active. Use the normal launch with the running runtime.'
}
$root = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$config = (New-Item -ItemType Directory -Path (Join-Path $root 'config')).FullName
$logs = (New-Item -ItemType Directory -Path (Join-Path $root 'logs')).FullName
$profile = (New-Item -ItemType Directory -Path (Join-Path $root 'player')).FullName
$registry = Join-Path $root 'openvrpaths.vrpath'
@{ jsonid = 'vrpathreg'; version = 1; runtime = @($SteamVR); config = @($config)
    log = @($logs); external_drivers = @() } | ConvertTo-Json |
    Set-Content -Encoding ascii -LiteralPath $registry
@{ steamvr = @{ forcedDriver = 'null'; requireHmd = $false; activateMultipleDrivers = $false
                enableHomeApp = $false; supersampleScale = 1.0 }
   driver_null = @{ enable = $true } } | ConvertTo-Json |
    Set-Content -Encoding ascii -LiteralPath (Join-Path $config 'steamvr.vrsettings')

function Get-SettingsInventory {
    $steam = Split-Path (Split-Path (Split-Path $SteamVR))
    $files = @('config\steamvr.vrsettings', 'config\config.vdf', 'config\virtualgamepadinfo.txt',
               'steamapps\libraryfolders.vdf')
    foreach ($relative in $files) {
        $path = Join-Path $steam $relative
        if (Test-Path -LiteralPath $path) {
            $file = Get-Item -LiteralPath $path
            [pscustomobject]@{ file = $relative; modifiedUtc = $file.LastWriteTimeUtc.ToString('o')
                              sha256 = (Get-FileHash -LiteralPath $path).Hash }
        } else {
            [pscustomobject]@{ file = $relative; modifiedUtc = $null; sha256 = $null }
        }
    }
    [pscustomobject]@{ file = 'HKLM OpenXR ActiveRuntime'; modifiedUtc = $null
                      value = (Get-ItemPropertyValue 'HKLM:\SOFTWARE\Khronos\OpenXR\1' ActiveRuntime -ErrorAction SilentlyContinue) }
}

$before = @(Get-SettingsInventory)
$saved = @{}
foreach ($name in 'VR_PATHREG_OVERRIDE', 'VR_FORCE_TEST_DRIVER') {
    $saved[$name] = [Environment]::GetEnvironmentVariable($name)
}
$env:VR_PATHREG_OVERRIDE = $registry
$env:VR_FORCE_TEST_DRIVER = 'null'
$job = $null
$app = $null

try {
    $pathReport = (& (Join-Path $bin 'vrpathreg.exe') show | Out-String)
    $pathReport | Set-Content -LiteralPath (Join-Path $root 'paths.txt')
    if (!$pathReport.Contains($config) -or !$pathReport.Contains($logs) -or
        $pathReport.Contains('External Drivers:')) {
        throw 'OpenVR did not confirm the temporary config, logs and empty external driver list.'
    }
    Add-Type -Path (Join-Path $PSScriptRoot 'ProbeProcessJob.cs')
    $job = [ProbeProcessJob]::new()
    $headsetReady = $false
    $server = $job.Start((Join-Path $bin 'vrserver.exe'), $bin, '', $true)
    Start-Sleep -Seconds 3
    $compositor = $job.Start((Join-Path $bin 'vrcompositor.exe'), $bin, '', $true)
    $serverLog = Join-Path $logs 'vrserver.txt'
    foreach ($attempt in 1..10) {
        if ((Test-Path -LiteralPath $serverLog) -and
            (Select-String -LiteralPath $serverLog -SimpleMatch 'Active HMD set to null.')) {
            $headsetReady = $true
            break
        }
        Start-Sleep -Milliseconds 500
    }
    if (!$headsetReady) { throw 'The Null HMD did not activate.' }

    # Direct launch only. The path is an experimental positional argument for these builds.
    $arguments = if ($Product -eq 'HereSphere') {
        '"{0}" -windowed -ResX=1280 -ResY=720 -nosplash -UserDir="{1}" -abslog="{1}\engine.log"' -f $Media, $profile
    } else {
        '"{0}" -screen-fullscreen 0 -screen-width 1280 -screen-height 720 -logFile "{1}\engine.log"' -f $Media, $profile
    }
    $app = $job.Start($Player, (Split-Path $Player), $arguments, $false)
    $observations = foreach ($second in 1..$ObserveSeconds) {
        Start-Sleep -Seconds 1
        $app.Refresh()
        [pscustomobject]@{ utc = [DateTime]::UtcNow.ToString('o'); alive = !$app.HasExited
            mainWindow = if (!$app.HasExited) { $app.MainWindowTitle } else { $null }
            exitCode = if ($app.HasExited) { $app.ExitCode } else { $null } }
        if ($app.HasExited) { break }
    }
    [pscustomobject]@{ product = $Product; executable = $Player; session = $session
        executableSha256 = (Get-FileHash -LiteralPath $Player).Hash
        media = $Media; mediaSha256 = $mediaHash
        nullHeadsetActivated = $headsetReady; arguments = $arguments; samples = @($observations) } |
        ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $root 'processes.json')
} finally {
    try {
        try {
            if ($app -and !$app.HasExited -and $app.CloseMainWindow()) {
                $null = $app.WaitForExit(2500)
            }
        } finally {
            if ($job) {
                try {
                    $job.Stop()
                    for ($attempt = 0; $attempt -lt 20 -and $job.ActiveProcesses(); $attempt++) {
                        Start-Sleep -Milliseconds 100
                    }
                    $remaining = $job.ActiveProcesses()
                    Set-Content -LiteralPath (Join-Path $root 'remaining-job-processes.txt') -Value $remaining
                    if ($remaining) { throw "The process job still reports $remaining members." }
                } finally {
                    $job.Dispose()
                }
            }
        }
    } finally {
        foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
        $after = @(Get-SettingsInventory)
        $preJson = ConvertTo-Json -InputObject $before
        $postJson = ConvertTo-Json -InputObject $after
        [pscustomobject]@{ before = $before; after = $after; unchanged = $preJson -eq $postJson } |
            ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $root 'settings-integrity.json')
        if ($preJson -ne $postJson) { throw 'Monitored host settings changed during the run.' }
    }
}
