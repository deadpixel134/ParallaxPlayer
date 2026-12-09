[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Installer,
    [Parameter(Mandatory)][string]$Media,
    [string]$Report,
    [switch]$ReleaseInstaller,
    [string]$FormatPython,
    [string]$FormatReport,
    [string]$IntegrationPython,
    [string]$IntegrationReport,
    [string]$StereoFixture = (Join-Path $env:TEMP 'ParallaxPlayer-acceptance-v2-final/FiniteFar_180_SBS.mp4'),
    [string]$PanelReport,
    [string]$DetectionReport,
    [string]$DetectionFfmpeg,
    [string]$QueueReport,
    [string]$DesktopReportDirectory,
    [string]$DesktopPython
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$setup = Get-Item -LiteralPath $Installer
$mediaPath = (Resolve-Path -LiteralPath $Media).Path
$product = if ($ReleaseInstaller) { 'Parallax Player' } else { 'Parallax Player Packaging Smoke' }
$productId = if ($ReleaseInstaller) { 'ParallaxPlayer' } else { 'ParallaxPlayer.PackagingSmoke' }
$suffix = if ($ReleaseInstaller) { 'setup' } else { 'smoke-setup' }
if ($setup.VersionInfo.ProductName -ne $product -or
    $setup.Name -notmatch "^ParallaxPlayer-\d+\.\d+\.\d+-win-x64-$suffix\.exe$") {
    throw "Expected a matching installer for $product."
}
if ($FormatPython -and !$FormatReport) {
    throw 'Supply -FormatReport to preserve the installed format matrix.'
}
if ($IntegrationPython -and !$IntegrationReport) { throw 'Supply -IntegrationReport for library and stereo results.' }
if ($IntegrationPython) {
    $stereoPath = (Resolve-Path -LiteralPath $StereoFixture).Path
    if ((Get-FileHash -LiteralPath $stereoPath).Hash -ne 'c13ed1c648faf2c48fcb1ec7b273ea9198615cb927d860b4e375c6efd73d00e0') {
        throw 'The stereo and queue checks require the v2 FiniteFar fixture.'
    }
}
if ($DetectionReport -and (!$IntegrationPython -or !$DetectionFfmpeg)) { throw 'Detection checks require a Python with OpenCV and a fixture encoder.' }
if ($QueueReport -and !$IntegrationPython) { throw 'Queue checks require -IntegrationPython.' }
if ($DesktopReportDirectory -and !$DesktopPython) { throw 'Supply -DesktopPython with the Windows UI test dependencies.' }

function Start-TestProcess([string]$File, [string]$Arguments, [string]$WorkingDirectory, [int]$Timeout = 40) {
    $process = Start-Process -FilePath $File -ArgumentList $Arguments -WorkingDirectory $WorkingDirectory -WindowStyle Hidden -PassThru
    try {
        if (!$process.WaitForExit($Timeout * 1000)) {
            Stop-Process -InputObject $process
            throw "Timed out after $Timeout seconds: $File"
        }
        return $process.ExitCode
    } finally {
        $process.Dispose()
    }
}

function Test-NoArgumentShortcut([string]$Link, [string]$Target, [string]$WorkingDirectory) {
    if (-not ('ParallaxShortcutWindows' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public sealed class ParallaxShortcutWindows : IDisposable {
    private delegate bool WindowCallback(IntPtr hwnd, IntPtr param);
    private delegate void EventCallback(IntPtr hook, uint type, IntPtr hwnd, int objectId, int childId, uint thread, uint time);
    [StructLayout(LayoutKind.Sequential)]
    private struct Message {
        public IntPtr hwnd;
        public uint message;
        public UIntPtr wparam;
        public IntPtr lparam;
        public uint time;
        public int x, y;
    }
    public sealed class Window {
        public long Handle { get; set; }
        public uint Pid { get; set; }
        public string Class { get; set; }
        public string Title { get; set; }
        public bool Visible { get; set; }
    }
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, IntPtr param);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder text, int count);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int count);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", SetLastError=true)] private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll", SetLastError=true)] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, EventCallback callback, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern bool PeekMessage(out Message message, IntPtr hwnd, uint min, uint max, uint flags);

    private readonly EventCallback callback;
    private readonly IntPtr hook;
    public readonly List<Window> ShownConsoles = new List<Window>();
    public ParallaxShortcutWindows() {
        callback = Observe;
        const uint WindowShow = 0x8002;
        hook = SetWinEventHook(WindowShow, WindowShow, IntPtr.Zero, callback, 0, 0, 0);
        if (hook == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
    }
    private static Window Read(IntPtr hwnd, uint pid, string klass) {
        var title = new StringBuilder(512);
        GetWindowText(hwnd, title, title.Capacity);
        return new Window { Handle = hwnd.ToInt64(), Pid = pid, Class = klass, Title = title.ToString(), Visible = IsWindowVisible(hwnd) };
    }
    private static string ClassName(IntPtr hwnd) {
        var text = new StringBuilder(256);
        GetClassName(hwnd, text, text.Capacity);
        return text.ToString();
    }
    private void Observe(IntPtr hook, uint type, IntPtr hwnd, int objectId, int childId, uint thread, uint time) {
        if (objectId != 0 || childId != 0 || hwnd == IntPtr.Zero || GetAncestor(hwnd, 2) != hwnd) return;
        string klass = ClassName(hwnd);
        if (klass != "ConsoleWindowClass" && klass != "CASCADIA_HOSTING_WINDOW_CLASS") return;
        GetWindowThreadProcessId(hwnd, out uint pid);
        ShownConsoles.Add(Read(hwnd, pid, klass));
    }
    public static Window[] OwnedWindows(uint pid) {
        var rows = new List<Window>();
        EnumWindows((hwnd, ignored) => {
            GetWindowThreadProcessId(hwnd, out uint owner);
            if (pid == owner) rows.Add(Read(hwnd, pid, ClassName(hwnd)));
            return true;
        }, IntPtr.Zero);
        return rows.ToArray();
    }
    public static void PumpEvents() { PeekMessage(out _, IntPtr.Zero, 0, 0, 0); }
    public static bool ClosePlayerWindow(long handle, uint pid) {
        var hwnd = new IntPtr(handle);
        GetWindowThreadProcessId(hwnd, out uint owner);
        return owner == pid && Read(hwnd, pid, ClassName(hwnd)).Title == "Parallax Player · PC" &&
            PostMessage(hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero);
    }
    public void Dispose() {
        UnhookWinEvent(hook);
        GC.KeepAlive(callback);
    }
}
'@
    }
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($Target))
    try {
        $reader.BaseStream.Position = 60
        $reader.BaseStream.Position = $reader.ReadInt32() + 24 + 68
        $subsystem = $reader.ReadUInt16()
    } finally {
        $reader.Dispose()
    }

    # Keep the user's live OpenXR runtime out of this fallback test.
    $previousRuntime = $env:XR_RUNTIME_JSON
    $process = $null
    $probe = [ParallaxShortcutWindows]::new()
    try {
        $env:XR_RUNTIME_JSON = Join-Path $WorkingDirectory 'deliberately-missing-openxr.json'
        $process = Start-Process -FilePath $Link -WorkingDirectory $WorkingDirectory -PassThru
        $deadline = [DateTime]::UtcNow.AddSeconds(15)
        do {
            [ParallaxShortcutWindows]::PumpEvents()
            $owned = @([ParallaxShortcutWindows]::OwnedWindows($process.Id))
            $playerWindows = @($owned | Where-Object { $_.Title -ceq 'Parallax Player · PC' -and $_.Visible })
            if ($playerWindows.Count -ne 0 -or $process.HasExited) { break }
            Start-Sleep -Milliseconds 25
        } while ([DateTime]::UtcNow -lt $deadline)
        if ($process.HasExited -or $playerWindows.Count -ne 1 -or $process.Path -ne $Target) {
            throw "The no-argument shortcut did not expose one owned PC companion: $(ConvertTo-Json -InputObject $owned -Compress)."
        }
        $native = Get-CimInstance Win32_Process -Filter "ProcessId = $($process.Id)"
        if ($native.CommandLine.Trim().Trim('"') -ne $Target) {
            throw 'The shortcut default process received unexpected arguments.'
        }
        $playerWindow = $playerWindows[0]
        $closeRequested = [ParallaxShortcutWindows]::ClosePlayerWindow($playerWindow.Handle, $process.Id)
        $deadline = [DateTime]::UtcNow.AddSeconds(15)
        while (!$process.HasExited -and [DateTime]::UtcNow -lt $deadline) {
            [ParallaxShortcutWindows]::PumpEvents()
            Start-Sleep -Milliseconds 25
        }
        [ParallaxShortcutWindows]::PumpEvents()
        # Depending on the console host, Windows can attribute the HWND to a different PID.
        $consoleWindows = @($probe.ShownConsoles | Where-Object {
            $_.Pid -eq $process.Id -or $_.Title -like '*ParallaxPlayer.exe*' -or $_.Title -like '*Parallax Player*'
        })
        $result = [ordered]@{
            windowTitle = $playerWindow.Title
            playerPid = $process.Id
            ownedWindows = $owned
            consoleShowEvents = $consoleWindows
            peSubsystem = $subsystem
            passedArguments = 0
            wmClosePosted = $closeRequested
            exitAfterClose = if ($process.HasExited) { $process.ExitCode }
            stoppedByHarness = !$process.HasExited
            xrRuntime = 'deliberately unavailable for this process'
        }
        if (!$closeRequested -or !$process.HasExited -or $process.ExitCode -ne 0 -or
            $subsystem -ne 2 -or $consoleWindows.Count -ne 0) {
            throw "Shortcut expected GUI subsystem, no observed player console, and exit 0 after WM_CLOSE. $(ConvertTo-Json -InputObject $result -Depth 5 -Compress)"
        }
        return $result
    } finally {
        $env:XR_RUNTIME_JSON = $previousRuntime
        $probe.Dispose()
        if ($process) {
            if (!$process.HasExited) { Stop-Process -InputObject $process }
            $process.Dispose()
        }
    }
}

$base = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
    [Microsoft.Win32.RegistryHive]::CurrentUser, [Microsoft.Win32.RegistryView]::Registry64)
$uninstallKey = "Software\Microsoft\Windows\CurrentVersion\Uninstall\$productId"
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) "$product.lnk"

function Get-SmokeRegistration {
    $key = $base.OpenSubKey($uninstallKey)
    if ($null -ne $key) {
        try {
            [pscustomobject]@{
                InstallLocation = $key.GetValue('InstallLocation')
                Version = $key.GetValue('DisplayVersion')
            }
        } finally {
            $key.Dispose()
        }
    }
}

function Invoke-SmokeUninstall([string]$Directory) {
    $registration = Get-SmokeRegistration
    if ($null -eq $registration -or $registration.InstallLocation -ne $Directory) {
        throw 'The uninstall entry does not point to this smoke directory.'
    }
    # Running a scratch copy with _?= makes NSIS execute directly in this
    # process so its exit code reflects the actual uninstall.
    $copy = Join-Path $root 'Uninstall-smoke.exe'
    Copy-Item -LiteralPath (Join-Path $Directory 'Uninstall.exe') -Destination $copy -Force
    $result = Start-TestProcess $copy "/S _?=$Directory" $root
    if ($result -ne 0) { throw "Removal failed with exit code $result." }
}

if ((Get-SmokeRegistration) -or (Test-Path -LiteralPath $shortcut)) {
    throw "An existing $product registration or shortcut must be preserved. Run the test on a clean profile."
}
$root = (New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) "Parallax-smoke-$([guid]::NewGuid())")).FullName
$install = Join-Path $root 'installed player'
$occupied = (New-Item -ItemType Directory -Path (Join-Path $root 'occupied folder')).FullName
$setupPath = $setup.FullName
$log = Join-Path $root 'player.jsonl'
$profile = Join-Path $root 'isolated profile'
try {
    $existing = Join-Path $occupied 'keep.txt'
    Set-Content -LiteralPath $existing -Value 'existing content'
    $refused = Start-TestProcess $setupPath "/S /D=$occupied" $root
    if ($refused -ne 5 -or (Get-Content -Raw -LiteralPath $existing).Trim() -ne 'existing content' -or
        (Get-SmokeRegistration)) {
        throw "Installer did not safely refuse a nonempty folder. Exit $refused."
    }
    $installed = Start-TestProcess $setupPath "/S /D=$install" $root
    if ($installed -ne 0) { throw "Setup failed with exit code $installed." }
    $registration = Get-SmokeRegistration
    if ($null -eq $registration -or $registration.InstallLocation -ne $install -or
        $registration.Version -ne $setup.VersionInfo.ProductVersion -or !(Test-Path -LiteralPath $shortcut)) {
        throw 'Version, uninstall registration, or per-user Start menu shortcut failed validation.'
    }
    $existingInstall = Start-TestProcess $setupPath "/S /D=$install" $root
    if ($existingInstall -ne 4) { throw "Expected installed-product guard. Exit $existingInstall." }
    $manifest = Join-Path $install 'payload-sha256.txt'
    $entries = Get-Content -LiteralPath $manifest
    foreach ($entry in $entries) {
        $expected, $relative = $entry -split '  ', 2
        $file = Join-Path $install $relative
        if ((Get-FileHash -LiteralPath $file).Hash -ne $expected) { throw "Payload hash mismatch: $relative" }
    }
    $buildInfoPath = Join-Path $install 'build-info.json'
    $buildInfo = if (Test-Path -LiteralPath $buildInfoPath) {
        Get-Content -LiteralPath $buildInfoPath -Raw | ConvertFrom-Json -AsHashtable
    }
    if ($buildInfo -and $buildInfo['mode'] -eq 'Build' -and
        (!$buildInfo['sourceCommit'] -or !$buildInfo['sourceTree'] -or $buildInfo['sourceDirty'])) {
        throw 'Source-build verification requires a clean Git checkout with commit and tree identity.'
    }

    $comfort = [Runtime.InteropServices.NativeLibrary]::Load((Join-Path $install 'parallax_comfort.dll'))
    try {
        $symbols = @('pc_create', 'pc_reset', 'pc_update', 'pc_update_rectified', 'pc_sample', 'pc_sample_frame', 'pc_destroy')
        if ($IntegrationPython) { $symbols += @('pc_gpu_create','pc_gpu_update','pc_gpu_measure_focus','pc_gpu_poll','pc_gpu_destroy') }
        foreach ($symbol in $symbols) {
            $null = [Runtime.InteropServices.NativeLibrary]::GetExport($comfort, $symbol)
        }
    } finally {
        [Runtime.InteropServices.NativeLibrary]::Free($comfort)
    }
    $app = Join-Path $install 'ParallaxPlayer.exe'
    $appHash = (Get-FileHash -LiteralPath $app).Hash
    $assemblyHash = (Get-FileHash -LiteralPath (Join-Path $install 'ParallaxPlayer.dll')).Hash
    $link = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut)
    if ($link.TargetPath -ne $app) { throw 'Start menu shortcut points to the wrong executable.' }
    $help = Start-TestProcess $app '--help' $root
    if ($help -ne 0) { throw "Installed apphost failed to launch. Exit $help." }
    $cue = Join-Path $root 'scenario.txt'
    Set-Content -LiteralPath $cue -Value '0 audio no' -Encoding utf8
    $launch = Start-TestProcess $shortcut ('--simulator --seconds 4 --file "{0}" --script "{1}" --profile "{2}" --log "{3}"' -f
        $mediaPath, $cue, $profile, $log) $root
    if ($launch -ne 0) {
        if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Tail 8 | Out-Host }
        throw "Installed simulator failed. Exit $launch."
    }
    $events = @(Get-Content -LiteralPath $log | ForEach-Object { ConvertFrom-Json -InputObject $_ })
    $display = $events | Where-Object kind -eq 'display' | Select-Object -First 1
    $scene = $events | Where-Object kind -eq 'first-scene-frame' | Select-Object -First 1
    $exitEvent = $events | Where-Object kind -eq 'exit' | Select-Object -Last 1
    if (!$display -or !$scene -or !$exitEvent -or $exitEvent.data.sceneFrames -lt 1) {
        throw 'Simulator did not render the media and exit cleanly. Inspect the player journal.'
    }
    $finalMetrics = $exitEvent.data.metrics
    $mediaSamples = @($events | Where-Object kind -eq 'sample' | ForEach-Object { $_.data.metrics.media })
    $distinctPts = @($mediaSamples | Where-Object { $null -ne $_.VideoPts } |
        ForEach-Object VideoPts | Sort-Object -Unique)
    if ($finalMetrics.media.Position -lt 2.5 -or $finalMetrics.Frames -lt 20) {
        throw "Media progression was insufficient. Position $($finalMetrics.media.Position), frames $($finalMetrics.Frames), sampled PTS $($distinctPts.Count)."
    }
    if ($FormatPython) {
        & $FormatPython (Join-Path $PSScriptRoot '../validation/format_matrix.py') $app $FormatReport
        if ($LASTEXITCODE) { throw 'Installed format checks failed. See the format report.' }
    }
    if ($IntegrationPython) {
        & $IntegrationPython (Join-Path $PSScriptRoot '../validation/installed_player.py') $app $stereoPath $IntegrationReport
        if ($LASTEXITCODE) { throw 'Installed library and stereo checks failed.' }
    }
    if ($PanelReport) {
        & (Join-Path $PSScriptRoot '../validation/ui/verify-release-controls.ps1') -Player $app -Report $PanelReport
    }
    if ($DetectionReport) {
        $cases = Join-Path $root 'detected-formats'
        & $IntegrationPython -B (Join-Path $PSScriptRoot '../player/test/formats.py') --exe $app --ffmpeg $DetectionFfmpeg --out $cases
        if ($LASTEXITCODE) { throw 'Installed random-frame format detection failed.' }
        Copy-Item -LiteralPath (Join-Path $cases 'results.json') -Destination $DetectionReport
    }
    if ($QueueReport) {
        $queueJson = & $IntegrationPython -B (Join-Path $PSScriptRoot '../player/test/media/queue_playback.py') --player $app --fixture $stereoPath
        if ($LASTEXITCODE) { throw 'Installed playlist continuation failed.' }
        [ordered]@{assemblySha256=$assemblyHash; playback=(($queueJson -join [Environment]::NewLine) | ConvertFrom-Json)} |
            ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $QueueReport -Encoding utf8
    }
    if ($DesktopReportDirectory) {
        & $DesktopPython -B (Join-Path $PSScriptRoot '../validation/desktop_companion.py') $app (Split-Path -Parent $StereoFixture) $DesktopReportDirectory
        if ($LASTEXITCODE) { throw 'Installed PC operator checks failed.' }
        $pcResult = Get-Content -Raw -LiteralPath (Join-Path $DesktopReportDirectory 'results.json') | ConvertFrom-Json
        if ($pcResult.player_dll_sha256 -ne $assemblyHash) { throw 'PC operator check used a different player assembly.' }
    }
    $sentinel = Join-Path $install 'assets/unowned-smoke-file.txt'
    Set-Content -LiteralPath $sentinel -Value 'preserve on uninstall'
    Invoke-SmokeUninstall $install
    if ((Get-SmokeRegistration) -or (Test-Path -LiteralPath $shortcut) -or
        !(Test-Path -LiteralPath $sentinel -PathType Leaf)) {
        throw 'Uninstall did not unregister, remove the shortcut, or preserve the unknown file.'
    }
    $left = @(Get-ChildItem -LiteralPath $install -File -Recurse -Force)
    if ($left.Count -ne 1 -or $left[0].FullName -ne $sentinel) {
        throw 'Uninstall left payload files behind.'
    }
    Remove-Item -LiteralPath $sentinel
    Remove-Item -LiteralPath (Split-Path -Parent $sentinel)
    $reinstall = Start-TestProcess $setupPath "/S /D=$install" $root
    if ($reinstall -ne 0 -or (Get-SmokeRegistration).InstallLocation -ne $install) {
        throw 'Reinstallation failed.'
    }
    $defaultLaunch = Test-NoArgumentShortcut $shortcut (Join-Path $install 'ParallaxPlayer.exe') $root
    Invoke-SmokeUninstall $install
    if ((Get-SmokeRegistration) -or (Test-Path -LiteralPath $shortcut)) { throw 'Reinstallation cleanup failed.' }
    $recovery = $null
    if (!$ReleaseInstaller) {
        $install = Join-Path $root 'stale player'
        if ((Start-TestProcess $setupPath "/S /D=$install" $root) -ne 0) { throw 'Stale fixture install failed.' }
        $encodedUninstaller = (Get-FileHash -LiteralPath (Join-Path $install 'Uninstall.exe')).Hash
        Rename-Item -LiteralPath $install -NewName 'moved player'
        New-Item -ItemType Directory -Path $install | Out-Null
        $staleFile = Join-Path $install 'existing file.txt'
        Set-Content -LiteralPath $staleFile -Value 'existing content'
        $recoveryDir = Join-Path $root 'recovered player'
        $withoutOptIn = Start-TestProcess $setupPath "/S /D=$recoveryDir" $root
        $occupiedRecovery = Start-TestProcess $setupPath "/S /RECOVERSTALE /D=$install" $root
        $testKey = $base.OpenSubKey($uninstallKey, $true)
        try {
            $testKey.SetValue('DisplayName', 'Unrelated test program')
            $foreignRegistration = Start-TestProcess $setupPath "/S /RECOVERSTALE /D=$recoveryDir" $root
            if ($testKey.GetValue('DisplayName') -ne 'Unrelated test program') {
                throw 'The installer modified an unrelated registration.'
            }
        } finally {
            $testKey.SetValue('DisplayName', $product)
            $testKey.Dispose()
        }
        $foreignLink = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut)
        $foreignLink.TargetPath = $existing
        $foreignLink.Save()
        try {
            $foreignShortcut = Start-TestProcess $setupPath "/S /RECOVERSTALE /D=$recoveryDir" $root
            if (!(Test-Path -LiteralPath $shortcut) -or
                (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut).TargetPath -ne $existing) {
                throw 'The unrelated shortcut was lost.'
            }
        } finally {
            $foreignLink.TargetPath = Join-Path $install 'ParallaxPlayer.exe'
            $foreignLink.Save()
        }
        if ($withoutOptIn -ne 4 -or $occupiedRecovery -ne 5 -or $foreignRegistration -ne 4 -or $foreignShortcut -ne 5 -or
            (Get-SmokeRegistration).InstallLocation -ne $install) {
            throw "Stale recovery guard exits differed: $withoutOptIn, $occupiedRecovery, $foreignRegistration, $foreignShortcut."
        }
        $recovered = Start-TestProcess $setupPath "/S /RECOVERSTALE /D=$recoveryDir" $root
        if ($recovered -ne 0) { throw "Stale recovery failed. Exit $recovered." }
        $install = $recoveryDir
        $recoveredTarget = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut).TargetPath
        if ((Get-SmokeRegistration).InstallLocation -ne $install -or
            $recoveredTarget -ne (Join-Path $install 'ParallaxPlayer.exe') -or
            (Get-Content -Raw -LiteralPath $staleFile).Trim() -ne 'existing content' -or
            (Get-FileHash -LiteralPath (Join-Path $root 'moved player/Uninstall.exe')).Hash -ne $encodedUninstaller) {
            throw 'Recovery did not preserve the old files or correctly register the new installation.'
        }
        Invoke-SmokeUninstall $install
        if ((Get-SmokeRegistration) -or (Test-Path -LiteralPath $shortcut)) { throw 'Recovery cleanup failed.' }
        $recovery = [ordered]@{
            silentWithoutOptInExit = $withoutOptIn
            occupiedRecoveryExit = $occupiedRecovery
            foreignRegistrationExit = $foreignRegistration
            foreignShortcutExit = $foreignShortcut
            recoveryExit = $recovered
            oldFilesPreserved = $true
        }
    }
    $result = [ordered]@{
        version = $registration.Version
        product = $product
        apphostSha256 = $appHash
        playerAssemblySha256 = $assemblyHash
        buildInfo = $buildInfo
        reinstallExit = $reinstall
        sameFolderReinstall = $true
        defaultShortcutLaunch = $defaultLaunch
        installerSha256 = (Get-FileHash -LiteralPath $setupPath).Hash.ToLowerInvariant()
        mediaSha256 = (Get-FileHash -LiteralPath $mediaPath).Hash.ToLowerInvariant()
        nonemptyDirectoryExit = $refused
        existingInstallExit = $existingInstall
        payloadHashesVerified = $entries.Count
        comfortAbiExportsVerified = $symbols.Count
        display = $display.data
        firstSceneFrame = $scene.data
        totalSceneFrames = $exitEvent.data.sceneFrames
        videoFrames = $finalMetrics.Frames
        finalMediaPositionSeconds = $finalMetrics.media.Position
        distinctSampledVideoPts = $distinctPts.Count
        staleRecovery = $recovery
        uninstall = 'registration and shortcut removed; unknown file preserved'
    } | ConvertTo-Json -Depth 8
    if ($Report) { Set-Content -LiteralPath $Report -Value $result -Encoding utf8 }
    $result
} finally {
    try {
        $registration = Get-SmokeRegistration
        if ($null -ne $registration -and $registration.InstallLocation -eq $install) {
            if (Test-Path -LiteralPath (Join-Path $install 'Uninstall.exe')) {
                Invoke-SmokeUninstall $install
            } elseif (!$ReleaseInstaller -and $install -eq (Join-Path $root 'stale player')) {
                # Test-only cleanup after a failed stale fixture, scoped to this disposable product.
                $base.DeleteSubKeyTree($uninstallKey, $false)
                Remove-Item -LiteralPath $shortcut -ErrorAction SilentlyContinue
            }
        }
    } finally {
        $base.Dispose()
        $resolved = (Resolve-Path -LiteralPath $root).Path
        $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
        if ($resolved.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -and
            (Split-Path -Leaf $resolved) -match '^Parallax-smoke-[0-9a-f-]{36}$') {
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}
