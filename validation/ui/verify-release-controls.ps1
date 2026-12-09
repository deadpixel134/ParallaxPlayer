param(
    [string]$Clip = (Join-Path $env:TEMP 'ParallaxPlayer-acceptance-v1/Approach_180_SBS.mp4'),
    [string]$Player = (Join-Path $PSScriptRoot '../../player/bin/Release/net10.0-windows/win-x64/ParallaxPlayer.exe'),
    [string]$Report
)

$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath $Player).Path
$clipPath = (Resolve-Path -LiteralPath $Clip).Path
$run = Join-Path $env:TEMP ('ParallaxReleaseControls-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory $run
$log = Join-Path $run 'engine.jsonl'
Write-Host "Release control evidence directory: $run"

# The ordinary simulator WndProc receives these key messages. No foreground
# activation, physical input, global key injection or application probes.
if (!('ParallaxReleaseWindow' -as [type])) {
    Add-Type @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

public static class ParallaxReleaseWindow
{
    private delegate bool EnumWindow(nint window, nint data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindow visitor, nint data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint owner);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int capacity);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool PostMessage(nint window, uint message, nint key, nint flags);

    public static nint Find(int pid)
    {
        nint match = 0;
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out uint owner);
            if (owner != pid) return true;
            var name = new StringBuilder(64);
            GetClassName(window, name, name.Capacity);
            if (name.ToString() != "Parallax Player") return true;
            match = window;
            return false;
        }, 0);
        return match;
    }

    public static void Send(int pid, nint window, int key, bool down)
    {
        GetWindowThreadProcessId(window, out uint owner);
        if (owner != pid) throw new InvalidOperationException("Simulator window ownership changed.");
        if (!PostMessage(window, down ? 0x100u : 0x101u, key, down ? 1 : unchecked((int)0xc0000001)))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    public static void Close(int pid, nint window)
    {
        GetWindowThreadProcessId(window, out uint owner);
        if (owner != pid || !PostMessage(window, 0x10, 0, 0))
            throw new InvalidOperationException("Could not close the isolated simulator window.");
    }
}
'@
}

function Read-Events {
    if (!(Test-Path -LiteralPath $log)) { return }
    foreach ($line in Get-Content -LiteralPath $log) {
        if ($line.EndsWith('}')) {
            $event = $line | ConvertFrom-Json
            if ($null -ne $event) { $event }
        }
    }
}

function Wait-State([string]$Name, [scriptblock]$Test) {
    $deadline = [Diagnostics.Stopwatch]::StartNew()
    do {
        $last = Read-Events | Where-Object kind -eq sample | Select-Object -Last 1
        if ($last -and (& $Test $last.data.metrics $last.data)) {
            Write-Host "Observed $Name"
            return
        }
        Start-Sleep -Milliseconds 80
    } while ($deadline.Elapsed.TotalSeconds -lt 5 -and !$process.HasExited)
    throw "Did not observe $Name in $log"
}

function Send-Key([int]$Key) {
    [ParallaxReleaseWindow]::Send($process.Id, $window, $Key, $true)
    Start-Sleep -Milliseconds 90
    [ParallaxReleaseWindow]::Send($process.Id, $window, $Key, $false)
    Start-Sleep -Milliseconds 100
}

$process = Start-Process -FilePath $exe -WindowStyle Hidden -PassThru `
    -ArgumentList "--simulator --file `"$clipPath`" --loop --seconds 11 --profile `"$run/profile`" --log `"$log`"" `
    -RedirectStandardOutput "$run/stdout.log" -RedirectStandardError "$run/stderr.log"
try {
    Wait-State 'autoplay with panel hidden' { param($m) $m.media.Loaded -and !$m.media.Paused -and !$m.panel }
    $window = [ParallaxReleaseWindow]::Find($process.Id)
    if ($window -eq [IntPtr]::Zero) { throw 'No StereoKit simulator window belonging to the Release player.' }

    Send-Key 0x20 # Space
    Wait-State 'Space pauses playback' { param($m) $m.media.Paused }
    Send-Key 0x09 # Tab
    Wait-State 'Tab reopens the panel' { param($m) $m.panel }

    Send-Key 0x0d # Enter, with no keyboard focus
    Start-Sleep -Milliseconds 350
    Wait-State 'unfocused Enter leaves the panel open' { param($m) $m.panel }
    Send-Key 0x28 # Down focuses the close-panel control
    Send-Key 0x0d # Enter
    Wait-State 'focused Enter closes the panel' { param($m) !$m.panel }

    Send-Key 0x52 # R
    Send-Key 0x27 # Right
    Wait-State 'Right seeks forward with panel hidden' { param($m) $m.media.Position -ge 4.8 }
    Send-Key 0x25 # Left
    Wait-State 'Left seeks back with panel hidden' { param($m) $m.media.Position -lt 2.0 }
    Send-Key 0x20 # Space
    Wait-State 'Space resumes with panel hidden' { param($m) !$m.media.Paused -and !$m.panel }
    if (!$process.WaitForExit(15000) -or $process.ExitCode -ne 0) { throw 'Release simulator did not exit cleanly.' }

    $events = @(Read-Events)
    $commands = $events | Where-Object kind -eq command | ForEach-Object data
    $actual = ($commands | ForEach-Object { "$($_.command) $($_.argument)".Trim() }) -join '|'
    $expected = "open $clipPath|recenter|toggle|panel|panel off|recenter|skip 5|skip -5|toggle"
    if ($actual -ne $expected) { throw "Unexpected Release command order: $actual" }
    $commands | Where-Object command -ne open | Format-Table command,argument
    Write-Host "ParallaxPlayer.dll SHA-256 $((Get-FileHash (Join-Path (Split-Path $exe) 'ParallaxPlayer.dll')).Hash)"
    Write-Host "libmpv-2.dll SHA-256 $((Get-FileHash (Join-Path (Split-Path $exe) 'libmpv-2.dll')).Hash)"
}
finally {
    if (!$process.HasExited) { $process.Kill() }
    $process.Dispose()
}

function Test-EmptyStart([string]$Name, [string]$Profile, [scriptblock]$Actions) {
    $log = Join-Path $run "$Name.jsonl"
    $process = Start-Process -FilePath $exe -WindowStyle Hidden -PassThru `
        -ArgumentList "--simulator --seconds 15 --profile `"$Profile`" --log `"$log`"" `
        -RedirectStandardOutput "$run/$Name-stdout.log" -RedirectStandardError "$run/$Name-stderr.log"
    try {
        Wait-State "$Name opened directly in the file explorer" { param($m,$s)
            $s.activePanel -eq 'Files' -and $s.libraryReady -and $m.panel -and !$m.media.Loaded }
        $window = [ParallaxReleaseWindow]::Find($process.Id)
        if ($window -eq [IntPtr]::Zero) { throw "No simulator window belonging to $Name." }
        & $Actions
        [ParallaxReleaseWindow]::Close($process.Id, $window)
        if (!$process.WaitForExit(10000) -or $process.ExitCode -ne 0) { throw "$Name did not exit cleanly." }
    }
    finally {
        if (!$process.HasExited) { $process.Kill() }
        $process.Dispose()
    }
}

$emptyProfile = Join-Path $run 'fresh-profile'
Test-EmptyStart 'fresh no-file launch' $emptyProfile {
    Send-Key 0x1b # Esc returns to home.
    Wait-State 'Escape from the explorer opened home' { param($m,$s) $s.activePanel -eq 'Player' }
    1..4 | ForEach-Object { Send-Key 0x28 }
    Send-Key 0x0d
    Wait-State 'keyboard opened settings from empty home' { param($m,$s) $s.activePanel -eq 'Options' }
}
$storedDefault = (Get-Content -LiteralPath (Join-Path $emptyProfile 'library.json') -Raw | ConvertFrom-Json).LastBrowsedFolder
$videos = [Environment]::GetFolderPath([Environment+SpecialFolder]::MyVideos)
if ($storedDefault -ne $videos -and $storedDefault -ne '') { throw 'Fresh launch selected neither Videos nor drives.' }

$library = Join-Path $run 'library'
$null = New-Item -ItemType Directory $library
$shortClip = Join-Path $env:TEMP 'ParallaxPlayer-acceptance-v2-final/Front_2D.mp4'
$names = @(1..8 | ForEach-Object {
    '{0:00}-한국어제목이아주비슷한파일의시리즈와촬영장소를구분하는긴영상제목-최종편집본-{0:00}_2D.mp4' -f $_
})
foreach ($name in $names) { Copy-Item -LiteralPath $shortClip -Destination (Join-Path $library $name) }
$log = Join-Path $run 'library.jsonl'
$first = Join-Path $library $names[0]
$process = Start-Process -FilePath $exe -WindowStyle Hidden -PassThru `
    -ArgumentList "--simulator --file `"$first`" --loop --seconds 33 --profile `"$run/library-profile`" --log `"$log`"" `
    -RedirectStandardOutput "$run/library-stdout.log" -RedirectStandardError "$run/library-stderr.log"

function Open-Library {
    Send-Key 0x09 # Tab opens transport
    Wait-State 'transport visible before library' { param($m) $m.panel }
    1..8 | ForEach-Object { Send-Key 0x28 } # Down reaches the direct file button.
    Send-Key 0x0d # Enter
    Start-Sleep -Milliseconds 250
}

try {
    Wait-State 'first long Korean filename loaded' { param($m) $m.media.Loaded -and !$m.panel -and
        (Split-Path -Leaf $m.media.Path) -eq $names[0] }
    $window = [ParallaxReleaseWindow]::Find($process.Id)
    if ($window -eq [IntPtr]::Zero) { throw 'No simulator window belonging to library test.' }
    Open-Library
    Send-Key 0x26 # Up focuses the next-page button.
    Send-Key 0x0d
    Send-Key 0x1b # Esc from browser returns to the transport.
    1..8 | ForEach-Object { Send-Key 0x28 }
    Send-Key 0x0d
    Start-Sleep -Milliseconds 250
    Send-Key 0x26 # The second page persisted while returning to transport.
    Send-Key 0x26 # The last visible long filename.
    Send-Key 0x0d
    Wait-State 'page two and keyboard focus opened exact 8th filename' { param($m) $m.media.Loaded -and !$m.panel -and
        (Split-Path -Leaf $m.media.Path) -eq $names[7] }
    Open-Library
    Send-Key 0x26
    Send-Key 0x26
    Send-Key 0x26
    Send-Key 0x26
    Send-Key 0x0d
    Wait-State 'reopening library retained second page and opened exact 7th filename' { param($m) $m.media.Loaded -and !$m.panel -and
        (Split-Path -Leaf $m.media.Path) -eq $names[6] }
    $opens = @(Read-Events | Where-Object { $_.kind -eq 'command' -and $_.data.command -eq 'open' } |
        ForEach-Object { Split-Path -Leaf $_.data.argument })
    if (($opens -join '|') -ne ($names[0],$names[7],$names[6] -join '|')) { throw 'Unexpected Release library load sequence.' }
    [ParallaxReleaseWindow]::Close($process.Id, $window)
    if (!$process.WaitForExit(10000) -or $process.ExitCode -ne 0) { throw 'Release library simulator did not exit cleanly.' }
    if ($Report) {
        $result = [ordered]@{ appSha256=(Get-FileHash -LiteralPath $exe).Hash
                              assemblySha256=(Get-FileHash -LiteralPath ([IO.Path]::ChangeExtension($exe,'.dll'))).Hash
                              testFileCount=$names.Count; openedFiles=$opens; windowClass='Parallax Player'
                              exitCode=$process.ExitCode; testMethod='Windows keyboard messages to owned simulator window' }
    }
}
finally {
    if (!$process.HasExited) { $process.Kill() }
    $process.Dispose()
}

Test-EmptyStart 'no-file relaunch' (Join-Path $run 'library-profile') {
    Send-Key 0x26 # The remembered file focus restores the second page.
    Send-Key 0x26 # The last file is the 8th fixture.
    Send-Key 0x0d
    Wait-State 'restored folder opened exact 8th file with the keyboard' { param($m)
        $m.media.Loaded -and !$m.panel -and (Split-Path -Leaf $m.media.Path) -eq $names[7] }
}
if ($Report) {
    $result.freshLaunchPage = 'Files'
    $result.restoredFolderOpenedFile = $names[7]
    $result | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $Report -Encoding utf8
}
