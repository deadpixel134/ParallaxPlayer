param(
    [string]$V1 = (Join-Path $env:TEMP 'ParallaxPlayer-acceptance-v1'),
    [string]$V2 = (Join-Path $env:TEMP 'ParallaxPlayer-acceptance-v2-final')
)

$ErrorActionPreference = 'Stop'
$player = (Resolve-Path (Join-Path $PSScriptRoot '../../player')).Path
$exe = Join-Path $player 'bin/Debug/net10.0-windows/win-x64/ParallaxPlayer.exe'
if (!(Test-Path -LiteralPath $exe)) { throw 'Build the Debug player first.' }

$run = Join-Path $env:TEMP ('ParallaxPanelEvidence-' + [guid]::NewGuid().ToString('N'))
$fixture = Join-Path $env:PUBLIC ('ParallaxPanelFixture-' + [guid]::NewGuid().ToString('N'))
try {
    $library = Join-Path $fixture '시뮬레이터용 한글 파일 이름과 길이가 긴 폴더 경로를 검증하는 전용 라이브러리'
    $empty = Join-Path $library '00 비어 있는 폴더'
    $secondFolder = Join-Path $library '07 Second Folder'
    $null = New-Item -ItemType Directory $run, $fixture, $library, $empty, $secondFolder
    $long = '01-한국어로 된 아주 긴 제목을 가진 가상현실 영상의 왼쪽과 오른쪽 눈을 확인하는 시험 파일_180_SBS'
    $stereo = "$long.mp4"
    $damaged = '02-손상된 영상_180_SBS.mp4'
    $flat = '03-Front_2D.mp4'
    $sphere = '04-Compass_360_MONO.mp4'
    $tb = '05-Front_180_TB.mp4'
    Copy-Item -LiteralPath (Join-Path $V1 'Approach_180_SBS.mp4') -Destination (Join-Path $library $stereo)
    foreach ($lang in 'eng','kor') {
        Copy-Item -LiteralPath (Join-Path $V1 "Approach_180_SBS.$lang.srt") -Destination (Join-Path $library "$long.$lang.srt")
    }
    $files = [ordered]@{
        'Retry_180_SBS.mp4' = $damaged
        'Front_2D.mp4' = $flat
        'Compass_360_MONO.mp4' = $sphere
        'Front_180_TB.mp4' = $tb
        'FiniteFar_180_SBS.mp4' = '06-FiniteFar_180_SBS.mp4'
    }
    foreach ($file in $files.GetEnumerator()) {
        Copy-Item -LiteralPath (Join-Path $V2 $file.Key) -Destination (Join-Path $library $file.Value)
    }
    [IO.File]::SetLastWriteTimeUtc((Join-Path $library $damaged), [DateTime]::UtcNow.AddDays(1))
    Copy-Item -LiteralPath (Join-Path $V2 'Front_2D.mp4') -Destination (Join-Path $secondFolder 'External_2D.mp4')
    $similar = '07-같은장면의한국어제목과촬영장소를자세하게기록하고최종편집번호를구분하는영상'
    for ($n = 1; $n -le 6; $n++) {
        $tail = if ($n -eq 1) { '-1-' + ('아주긴제목구간' * 14) + '-첫번째' } else { "-$n" }
        Copy-Item -LiteralPath (Join-Path $V2 'Front_2D.mp4') -Destination (Join-Path $library "$similar$tail.mp4")
    }

    function Cue([string]$Kind, [string]$Value = '', [float]$Fraction = .5, [int]$Frames = 1) {
        @{ Kind = $Kind; Value = $Value; Fraction = $Fraction; Frames = $Frames }
    }
    $cues = @(
        (Cue wait 'page=Files')
        (Cue wait 'browser=listing')
        (Cue capture-wide '38-library-empty-start.png')
        (Cue click back)
        (Cue wait 'page=Player')
        (Cue capture '01-home.png')
        (Cue key Return)
        (Cue wait 'page=Player')
        (Cue wait 'focus=none')
        (Cue key Down)
        (Cue wait 'focus=help')
        (Cue capture-display '16-keyboard-focus.png')
        (Cue key Return)
        (Cue wait 'page=Help')
        (Cue capture '02-help.png')
        (Cue left-click back)
        (Cue wait 'page=Player')
        (Cue capture-hover files)
        (Cue wait 'page=Player')
        (Cue click files)
        (Cue wait 'page=Files')
        (Cue wait 'browser=listing')
        (Cue capture '03-files.png')
        (Cue capture-small '19-files-960x720.png')
        (Cue click sort)
        (Cue wait 'date-sort=true')
        (Cue wait 'browser=listing')
        (Cue hover 'entry-2')
        (Cue wait "focused-file=$damaged")
        (Cue click sort)
        (Cue wait 'date-sort=false')
        (Cue wait 'browser=listing')
        (Cue click favorite)
        (Cue wait 'favorites=true')
        (Cue click 'tab-favorites')
        (Cue wait 'library-tab=Favorites')
        (Cue click 'entry-0')
        (Cue wait 'library-tab=Folder')
        (Cue wait 'browser=listing')
        (Cue click 'entry-0')
        (Cue wait 'browser=empty')
        (Cue capture '04-empty.png')
        (Cue create-folder-item)
        (Cue click reload)
        (Cue wait 'has-file=새 파일.mp4')
        (Cue click 'folder-back')
        (Cue wait 'browser=listing')
        (Cue key PageDown)
        (Cue wait 'browser=page-2')
        (Cue hover 'entry-2')
        (Cue wait "focused-file=$similar-1-$('아주긴제목구간' * 14)-첫번째.mp4")
        (Cue click 'full-name')
        (Cue wait 'page=FileName')
        (Cue capture '26-full-filename.png')
        (Cue click back)
        (Cue wait 'page=Files')
        (Cue click prev)
        (Cue wait 'browser=listing')
        (Cue click 'entry-3')
        (Cue wait 'status=Error')
        (Cue capture '05-recovery.png')
        (Cue remember-error)
        (Cue click retry)
        (Cue wait 'retry=error')
        (Cue click files)
        (Cue wait 'page=Files')
        (Cue click 'entry-2')
        (Cue wait "file=$stereo")
        (Cue wait 'visible=false')
        (Cue wait 'hint=true')
        (Cue capture '18-rediscovery.jpg')
        (Cue wait 'hint=false')
        (Cue capture-video '06-vr180-without-panel.jpg')
        (Cue direct A)
        (Cue wait 'paused=true')
        (Cue direct B)
        (Cue wait 'page=Player')
        (Cue capture-fixed '07-playback.jpg')
        (Cue click files)
        (Cue wait 'page=Files')
        (Cue wait "selected-file=$stereo")
        (Cue capture-fixed '28-library-active-file.jpg')
        (Cue click 'tab-recent')
        (Cue wait 'library-tab=Recent')
        (Cue hover 'entry-0')
        (Cue wait "focused-file=$stereo")
        (Cue click back)
        (Cue wait 'page=Player')
        (Cue key Return)
        (Cue wait 'visible=true')
        (Cue key Down)
        (Cue wait 'focus=hide')
        (Cue key Down)
        (Cue wait 'focus=rewind')
        (Cue direct B)
        (Cue wait 'visible=false')
        (Cue wait 'paused=true')
        (Cue wait 'wake-ready=true')
        (Cue direct 'wake-left' .5 12)
        (Cue wait 'page=Player')
        (Cue wait 'paused=true')
        (Cue hover seek)
        (Cue drag-preview seek .5 8)
        (Cue wait 'seek=0.5')
        (Cue direct 'stick-left' .5 12)
        (Cue idle '' .5 3)
        (Cue direct 'stick-right' .5 12)
        (Cue key Left)
        (Cue click rewind)
        (Cue click forward)
        (Cue direct X)
        (Cue click recenter .5 10)
        (Cue click mute)
        (Cue wait 'mute=true')
        (Cue click mute)
        (Cue wait 'mute=false')
        (Cue drag volume .5 8)
        (Cue wait 'volume=50')
        (Cue click options)
        (Cue wait 'page=View')
        (Cue click 'playback-settings')
        (Cue wait 'page=Options')
        (Cue click 'speed-1.5')
        (Cue wait 'speed=1.5')
        (Cue click 'speed-1')
        (Cue wait 'speed=1')
        (Cue click view)
        (Cue wait 'page=View')
        (Cue capture '08-view.jpg')
        (Cue click 'projection-VR360')
        (Cue wait 'projection=VR360')
        (Cue click 'projection-VR180')
        (Cue wait 'projection=VR180')
        (Cue click 'layout-TB')
        (Cue wait 'layout=TB')
        (Cue click 'layout-SBS')
        (Cue wait 'layout=SBS')
        (Cue click swap)
        (Cue wait 'swap=true')
        (Cue click swap)
        (Cue wait 'swap=false')
        (Cue key Esc)
        (Cue wait 'page=Player')
        (Cue click options)
        (Cue wait 'page=View')
        (Cue click 'playback-settings')
        (Cue wait 'page=Options')
        (Cue click tracks)
        (Cue wait 'page=Tracks')
        (Cue click 'track-2')
        (Cue wait 'audio=2')
        (Cue capture '09-audio.jpg')
        (Cue click 'track-1')
        (Cue wait 'audio=1')
        (Cue click back)
        (Cue wait 'page=Player')
        (Cue click tracks)
        (Cue wait 'page=Tracks')
        (Cue click 'track-1')
        (Cue wait 'subtitle=1')
        (Cue click 'track-2')
        (Cue wait 'subtitle=2')
        (Cue click 'caption-1.25')
        (Cue wait 'caption-distance=1.25')
        (Cue click 'caption-0.75')
        (Cue wait 'caption-distance=0.75')
        (Cue capture '10-subtitles.jpg')
        (Cue click back)
        (Cue wait 'page=Player')
        (Cue drag seek .22 8)
        (Cue wait 'caption=true')
        (Cue idle '' .5 10)
        (Cue capture '22-transport-with-caption.jpg')
        (Cue click tracks)
        (Cue wait 'page=Tracks')
        (Cue click 'track-no')
        (Cue wait 'subtitle=no')
        (Cue click back)
        (Cue wait 'page=Player')
        (Cue direct Y)
        (Cue wait 'comfort=false')
        (Cue click play)
        (Cue wait 'paused=false')
        (Cue wait 'visible=false')
        (Cue key Tab)
        (Cue wait 'page=Player')
        (Cue click options)
        (Cue wait 'page=View')
        (Cue click 'playback-settings')
        (Cue wait 'page=Options')
        (Cue click files)
        (Cue wait 'page=Files')
        (Cue click 'entry-4')
        (Cue wait "file=$flat")
        (Cue wait 'projection=Flat')
        (Cue wait 'visible=false')
        (Cue capture-video '12-flat-without-panel.jpg')
        (Cue wait 'wake-ready=true')
        (Cue direct 'wake-right' .5 12)
        (Cue wait 'page=Player')
        (Cue click options)
        (Cue wait 'page=View')
        (Cue click 'playback-settings')
        (Cue wait 'page=Options')
        (Cue click files)
        (Cue wait 'page=Files')
        (Cue click 'entry-5')
        (Cue wait "file=$sphere")
        (Cue wait 'projection=VR360')
        (Cue wait 'visible=false')
        (Cue capture-video '13-vr360-front-without-panel.jpg')
        (Cue capture-rear '14-vr360-rear-without-panel.jpg')
        (Cue direct menu)
        (Cue wait 'page=Player')
        (Cue click options)
        (Cue wait 'page=View')
        (Cue click 'playback-settings')
        (Cue wait 'page=Options')
        (Cue click files)
        (Cue wait 'page=Files')
        (Cue key PageDown)
        (Cue click 'entry-0')
        (Cue wait "file=$tb")
        (Cue wait 'projection=VR180')
        (Cue wait 'layout=TB')
        (Cue wait 'visible=false')
        (Cue capture-video '17-vr180-tb-without-panel.jpg')
        (Cue direct B)
        (Cue wait 'page=Player')
        (Cue click options)
        (Cue wait 'page=View')
        (Cue click 'playback-settings')
        (Cue wait 'page=Options')
        (Cue click files)
        (Cue wait 'page=Files')
        (Cue click drives)
        (Cue wait 'browser=drives')
        (Cue click back)
        (Cue wait 'page=Player')
        (Cue change-source 'External_2D.mp4')
        (Cue wait 'file=External_2D.mp4')
        (Cue wait 'visible=false')
        (Cue direct menu)
        (Cue wait 'page=Player')
        (Cue click options)
        (Cue wait 'page=View')
        (Cue click 'playback-settings')
        (Cue wait 'page=Options')
        (Cue click files)
        (Cue wait 'folder=07 Second Folder')
        (Cue wait 'has-file=External_2D.mp4')
        (Cue click back)
        (Cue wait 'page=Player')
        (Cue click options)
        (Cue wait 'page=View')
        (Cue click 'playback-settings')
        (Cue wait 'page=Options')
        (Cue click close)
        (Cue wait 'status=Idle')
        (Cue pass)
    )

    $plan = Join-Path $run 'plan.json'
    $log = Join-Path $run 'engine.jsonl'
    $stdout = Join-Path $run 'stdout.log'
    $stderr = Join-Path $run 'stderr.log'
    @{ Browser = $library; Output = $run; Cues = $cues } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $plan
    $previous = $env:PARALLAX_PANEL_PROBE
    Write-Host "Simulator evidence directory: $run"
    try {
        $env:PARALLAX_PANEL_PROBE = $plan
        $p = Start-Process -FilePath $exe -ArgumentList "--simulator --loop --seconds 75 --log `"$log`" --profile `"$run/profile`"" `
            -WindowStyle Hidden -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru
        $p.WaitForExit()
    }
    finally {
        $env:PARALLAX_PANEL_PROBE = $previous
    }
    $messages = Get-Content -LiteralPath $stdout
    $messages | Select-String 'PANEL PROBE|failure'
    if ($p.ExitCode -ne 0 -or !($messages -match '^PANEL PROBE PASS')) { throw "Panel probe failed. See $stdout and $stderr." }

    $events = Get-Content -LiteralPath $log | ConvertFrom-Json
    $commands = $events | Where-Object kind -eq command | ForEach-Object data
    $skip = @($commands | Where-Object command -eq skip | ForEach-Object argument)
    if (($skip -join ',') -ne '-5,5,-5,-5,5') { throw "Unexpected seek commands from stick, keyboard or panel: $skip" }
    $opens = @($commands | Where-Object command -eq open | ForEach-Object { Split-Path -Leaf $_.argument })
    if (($opens -join '|') -ne "$damaged|$damaged|$stereo|$flat|$sphere|$tb|External_2D.mp4") { throw "Unexpected open or retry: $opens" }
    if (@($commands | Where-Object command -eq retry).Count -ne 1) { throw 'Expected exactly one retry command.' }
    $seek = @($commands | Where-Object command -eq seek)
    if ($seek.Count -ne 2) { throw "Expected two timeline seeks, found $($seek.Count)." }
    if (@($commands | Where-Object command -eq recenter).Count -ne 3) { throw 'Expected initial, direct X and panel recenter.' }
    if (@($commands | Where-Object command -eq comfort).Count -ne 0) { throw 'Unavailable correction generated a command.' }
    if (@($commands | Where-Object command -eq mute).Count -ne 2 -or
        @($commands | Where-Object command -eq volume).Count -ne 1) { throw 'Expected two mute toggles and one volume command.' }
    $frames = @($events | Where-Object kind -eq 'first-scene-frame' | ForEach-Object data)
    if ($frames.Count -ne 5 -or $frames[0].width -lt 3840) { throw 'Expected five real decoded scenes, starting with the 4K benchmark.' }
    $cues | Where-Object Kind -like 'capture*' | ForEach-Object {
        $capture = if ($_.Kind -eq 'capture-hover') { "hover-$($_.Value).png" } else { $_.Value }
        if (!(Test-Path -LiteralPath (Join-Path $run $capture))) { throw "Missing capture $capture" }
    }
    if (!(Test-Path -LiteralPath (Join-Path $run '27-seek-preview.png'))) { throw 'Missing timeline drag preview capture.' }
    $frames | Select-Object width,height,decoder | Format-Table
    Write-Host 'Passed cue, playback, capture and command-log assertions.'

    $wrong = Join-Path $run 'wrong-cue.json'
    $wrongLog = Join-Path $run 'wrong-cue.log'
    @{ Browser = $library; Output = $run; Cues = @(
        (Cue wait 'page=Files')
        (Cue click 'missing-control')
        (Cue pass)
    ) } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $wrong
    try {
        $env:PARALLAX_PANEL_PROBE = $wrong
        $negative = Start-Process -FilePath $exe -ArgumentList "--simulator --seconds 10 --profile `"$run/negative-profile`"" `
            -WindowStyle Hidden -RedirectStandardOutput $wrongLog -RedirectStandardError "$run/wrong-cue-native.log" -PassThru
        $negative.WaitForExit()
    }
    finally {
        $env:PARALLAX_PANEL_PROBE = $previous
    }
    if ($negative.ExitCode -ne 1 -or !(Select-String -LiteralPath $wrongLog -SimpleMatch 'target was absent')) {
        throw "An invalid control cue must fail. See $wrongLog."
    }
    Write-Host 'Invalid control cue failed as expected.'
    Write-Host "ParallaxPlayer.dll SHA-256 $((Get-FileHash (Join-Path (Split-Path $exe) 'ParallaxPlayer.dll')).Hash)"
    Write-Host "libmpv-2.dll SHA-256 $((Get-FileHash (Join-Path (Split-Path $exe) 'libmpv-2.dll')).Hash)"
}
finally {
    if (Test-Path -LiteralPath $fixture) {
        $expected = [IO.Path]::GetFullPath($env:PUBLIC).TrimEnd('\') + '\ParallaxPanelFixture-'
        $resolved = (Resolve-Path -LiteralPath $fixture).Path
        if (!$resolved.StartsWith($expected, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Unexpected fixture path: $resolved"
        }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
