param(
    [string]$Clip = (Join-Path $env:TEMP 'ParallaxPlayer-acceptance-v1/Approach_180_SBS.mp4'),
    [string]$SecondClip = (Join-Path $env:TEMP 'ParallaxPlayer-acceptance-v2-final/FiniteFar_180_SBS.mp4')
)
$ErrorActionPreference = 'Stop'
$player = (Resolve-Path (Join-Path $PSScriptRoot '../../player/bin/Debug/net10.0-windows/win-x64/ParallaxPlayer.exe')).Path
$evidence = Join-Path $env:TEMP ('ParallaxQueueEvidence-' + [guid]::NewGuid().ToString('N'))
$fixture = Join-Path $env:PUBLIC ('ParallaxQueueFixture-' + [guid]::NewGuid().ToString('N'))
$root = Join-Path $fixture '시청할 영상'
$album = Join-Path $root '00 작업 폴더'
$deeper = Join-Path $album '하위 편집본'
$discard = Join-Path $root '01 휴지통 검증 폴더'
$hidden = Join-Path $root '숨은 테스트 폴더'
$null = New-Item -ItemType Directory $evidence,$fixture,$root,$album,$deeper,$discard,$hidden
[IO.File]::SetAttributes($hidden,[IO.FileAttributes]::Directory -bor [IO.FileAttributes]::Hidden)
$initial = '00-검증 시작 영상_180_SBS.mp4'
$a = '01-같은 제목의 편집본-A_180_SBS.mp4'
$b = '02-같은 제목의 편집본-B_180_SBS.mp4'
$toTrash = '03-휴지통 검증 파일.mp4'
foreach ($file in $initial,$a,$toTrash) {
    Copy-Item -LiteralPath $Clip -Destination (Join-Path $root $file)
}
Copy-Item -LiteralPath $SecondClip -Destination (Join-Path $root $b)
Copy-Item -LiteralPath $Clip -Destination (Join-Path $discard '하위 영상.mp4')
Copy-Item -LiteralPath $Clip -Destination (Join-Path $deeper '깊은 폴더 영상.mp4')
$now = [DateTime]::UtcNow
foreach ($index in 4..11) {
    $extra = Join-Path $root ('{0:00}-비슷한 한국어 제목을 공유하는 합성 영상-편집본{0:00}_180_SBS.mp4' -f $index)
    Copy-Item -LiteralPath $SecondClip -Destination $extra
    [IO.File]::SetLastWriteTimeUtc($extra,$now.AddHours(-$index))
}
[IO.File]::SetLastWriteTimeUtc((Join-Path $root $a),$now.AddMinutes(-1))
[IO.File]::SetLastWriteTimeUtc((Join-Path $root $b),$now.AddMinutes(-2))
[IO.File]::SetLastWriteTimeUtc((Join-Path $root $toTrash),$now.AddMinutes(-3))
[IO.File]::SetLastWriteTimeUtc((Join-Path $root $initial),$now.AddMinutes(-4))
[IO.Directory]::SetLastWriteTimeUtc($album,$now.AddMinutes(-1))
[IO.Directory]::SetLastWriteTimeUtc($discard,$now.AddMinutes(-2))
$paused = Join-Path $evidence 'startup.txt'
Set-Content -LiteralPath $paused -Value '0 pause'
Write-Host "Queue evidence directory: $evidence"
function Cue([string]$Kind, [string]$Value = '', [int]$Frames = 1, [float]$Fraction = .5) {
    @{ Kind=$Kind; Value=$Value; Fraction=$Fraction; Frames=$Frames }
}
function Run([string]$Name,$Cues) {
    $plan = Join-Path $evidence "$Name-cues.json"
    $stdout = Join-Path $evidence "$Name-stdout.log"
    $stderr = Join-Path $evidence "$Name-stderr.log"
    $log = Join-Path $evidence "$Name-engine.jsonl"
    @{Browser=$root; Output=$evidence; Cues=$Cues} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $plan
    $old = $env:PARALLAX_PANEL_PROBE
    try {
        $env:PARALLAX_PANEL_PROBE = $plan
        $p = Start-Process -FilePath $player -WindowStyle Hidden -PassThru -ArgumentList (
            "--simulator --seconds 75 --file `"$root/$initial`" --script `"$paused`" --profile `"$evidence/profile`" --log `"$log`""
        ) -RedirectStandardOutput $stdout -RedirectStandardError $stderr
        $p.WaitForExit()
    }
    finally { $env:PARALLAX_PANEL_PROBE = $old }
    Get-Content -LiteralPath $stdout | Select-String 'PANEL PROBE|"kind":"failure"'
    if ($p.ExitCode -ne 0 -or !(Select-String -LiteralPath $stdout -SimpleMatch 'PANEL PROBE PASS')) {
        throw "Queue probe failed; see $stdout"
    }
}
try {
    $first = @(
        (Cue wait "file=$initial")
        (Cue wait 'paused=true')
        (Cue wait 'page=Player')
        (Cue click options)
        (Cue wait 'page=View')
        (Cue click 'projection-Fisheye')
        (Cue wait 'projection=Fisheye')
        (Cue drag 'lens-fov' 8)
        (Cue wait 'fov=165')
        (Cue click 'projection-Fisheye360')
        (Cue wait 'projection=Fisheye360')
        (Cue wait 'format-status=Manual')
        (Cue capture-wide '37-fisheye-settings.png')
        (Cue click 'projection-VR180')
        (Cue wait 'projection=VR180')
        (Cue click back)
        (Cue wait 'page=Player')
        (Cue click files)
        (Cue wait 'browser=listing')
        (Cue wait 'lacks-file=숨은 테스트 폴더')
        (Cue capture-wide '30-library-three-panes.png')
        (Cue capture-fixed '36-library-same-camera.png')
        (Cue key PageDown)
        (Cue wait 'browser=page-2')
        (Cue key PageUp)
        (Cue wait 'browser=page-1')
        (Cue direct 'stick-right' 10)
        (Cue click 'location-detail')
        (Cue wait 'page=FileName')
        (Cue click back)
        (Cue wait 'browser=listing')
        (Cue click sort)
        (Cue wait 'date-sort=true')
        (Cue click 'entry-0')
        (Cue wait 'folder=00 작업 폴더')
        (Cue wait 'date-sort=false')
        (Cue click 'entry-0')
        (Cue wait 'folder=하위 편집본')
        (Cue click 'ancestor-1')
        (Cue wait 'folder=00 작업 폴더')
        (Cue click 'parent')
        (Cue wait 'browser=listing')
        (Cue wait 'date-sort=true')
        (Cue click 'select-2')
        (Cue click 'select-3')
        (Cue wait 'selected-count=2')
        (Cue capture-wide '31-library-multi-select.png')
        (Cue drag-away 'entry-2' 8)
        (Cue wait 'queue-count=0')
        (Cue group-drag 'entry-2' 8)
        (Cue wait 'queue-count=2')
        (Cue depth 'queue' 26 1)
        (Cue depth 'queue' 20 -1)
        (Cue click 'queue-name')
        (Cue wait 'page=QueueName')
        (Cue type '테스트 대기열')
        (Cue wait 'playlist-name=테스트 대기열')
        (Cue click 'queue-save')
        (Cue wait 'saved=테스트 대기열')
        (Cue capture-wide '33-library-saved-queue.png')
        (Cue click 'queue-entry-0')
        (Cue click 'queue-remove')
        (Cue wait 'queue-count=1')
        (Cue wait "present-path=$a")
        (Cue click 'saved-0')
        (Cue wait 'queue-count=2')
        (Cue click 'queue-entry-0')
        (Cue click 'queue-play')
        (Cue wait "file=$a")
        (Cue wait 'visible=false')
        (Cue direct B)
        (Cue wait 'page=Player')
        (Cue click files)
        (Cue wait 'browser=listing')
        (Cue direct 'stick-right' 10)
        (Cue click 'queue-next')
        (Cue wait "file=$b")
        (Cue wait 'visible=false')
        (Cue direct B)
        (Cue wait 'page=Player')
        (Cue click files)
        (Cue wait 'browser=listing')
        (Cue click 'queue-previous')
        (Cue wait "file=$a")
        (Cue wait 'visible=false')
        (Cue direct B)
        (Cue wait 'page=Player')
        (Cue click files)
        (Cue wait 'browser=listing')
        (Cue click 'select-2')
        (Cue click 'select-3')
        (Cue wait 'selected-count=0')
        (Cue click 'select-1')
        (Cue key PageDown)
        (Cue click 'select-0')
        (Cue key PageUp)
        (Cue wait 'selected-count=2')
        (Cue click trash)
        (Cue wait 'page=Trash')
        (Cue capture-wide '34-trash-confirmation.png')
        (Cue click 'trash-cancel')
        (Cue wait 'page=Files')
        (Cue wait "present-path=$toTrash")
        (Cue wait 'present-path=01 휴지통 검증 폴더/하위 영상.mp4')
        (Cue click trash)
        (Cue wait 'page=Trash')
        (Cue change-selection '01 휴지통 검증 폴더')
        (Cue click 'trash-confirm')
        (Cue wait 'trash-refused=true')
        (Cue wait "present-path=$toTrash")
        (Cue wait 'present-path=01 휴지통 검증 폴더/하위 영상.mp4')
        (Cue click 'select-1')
        (Cue wait 'selected-count=2')
        (Cue click trash)
        (Cue wait 'page=Trash')
        (Cue click 'trash-confirm')
        (Cue wait "missing-path=$toTrash")
        (Cue wait 'missing-path=01 휴지통 검증 폴더')
        (Cue wait 'browser=listing')
        (Cue capture-wide '35-trash-completion.png')
        (Cue pass)
    )
    Run 'queue' $first
    $commands = Get-Content -LiteralPath "$evidence/queue-engine.jsonl" | ConvertFrom-Json |
        Where-Object kind -eq command | ForEach-Object data
    if ($commands | Where-Object command -eq skip) { throw 'Horizontal stick in library must leave playback untouched.' }
    $relaunch = @(
        (Cue wait "file=$initial")
        (Cue wait 'page=Player')
        (Cue click files)
        (Cue wait 'browser=listing')
        (Cue wait 'date-sort=true')
        (Cue wait 'saved=테스트 대기열')
        (Cue click 'saved-0')
        (Cue wait 'queue-count=2')
        (Cue click 'entry-0')
        (Cue wait 'folder=00 작업 폴더')
        (Cue wait 'date-sort=false')
        (Cue click 'folder-back')
        (Cue wait 'browser=listing')
        (Cue wait 'date-sort=true')
        (Cue pass)
    )
    Run 'relaunch' $relaunch
}
finally {
    if (Test-Path -LiteralPath $fixture) {
        $expectedRoot = [IO.Path]::GetFullPath($env:PUBLIC).TrimEnd('\') + '\ParallaxQueueFixture-'
        $actualRoot = (Resolve-Path -LiteralPath $fixture).Path
        if (!$actualRoot.StartsWith($expectedRoot,[StringComparison]::OrdinalIgnoreCase)) {
            throw "Fixture cleanup is outside the intended public test folder: $actualRoot"
        }
        Remove-Item -LiteralPath $actualRoot -Recurse -Force
    }
}
