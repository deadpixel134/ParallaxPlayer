param(
    [string]$V1 = (Join-Path $env:TEMP 'ParallaxPlayer-acceptance-v1'),
    [string]$V2 = (Join-Path $env:TEMP 'ParallaxPlayer-acceptance-v2-final')
)

$ErrorActionPreference = 'Stop'
$player = (Resolve-Path (Join-Path $PSScriptRoot '../../player')).Path
$exe = (Resolve-Path (Join-Path $player 'bin/Debug/net10.0-windows/win-x64/ParallaxPlayer.exe')).Path
$plugin = (Resolve-Path (Join-Path $PSScriptRoot 'estimator/bin/Debug/net10.0-windows/PanelTestEstimator.dll')).Path
$run = Join-Path $env:TEMP ('ParallaxTransportEvidence-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory $run
Write-Host "Transport evidence directory: $run"
$start = Join-Path $run 'pause-on-open.txt'
Set-Content -LiteralPath $start -Value '0 pause'

function Cue([string]$Kind, [string]$Value = '', [float]$Fraction = .5, [int]$Frames = 1) {
    @{ Kind = $Kind; Value = $Value; Fraction = $Fraction; Frames = $Frames }
}

function Invoke-Probe([string]$Name, [string]$Clip, $Cues, [string]$Extra = '') {
    $plan = Join-Path $run "$Name.json"
    $journal = Join-Path $run "$Name-engine.jsonl"
    $stdout = Join-Path $run "$Name.log"
    @{ Browser = $run; Output = $run; Cues = $Cues } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $plan
    $previous = $env:PARALLAX_PANEL_PROBE
    try {
        $env:PARALLAX_PANEL_PROBE = $plan
        $p = Start-Process -FilePath $exe -WindowStyle Hidden -PassThru -ArgumentList (
            "--simulator --seconds 25 --file `"$Clip`" --script `"$start`" --log `"$journal`" --profile `"$run/$Name-profile`" $Extra"
        ) -RedirectStandardOutput $stdout -RedirectStandardError "$run/$Name-native.log"
        $p.WaitForExit()
    }
    finally {
        $env:PARALLAX_PANEL_PROBE = $previous
    }

    Get-Content -LiteralPath $stdout | Select-String 'PANEL PROBE|failure'
    if ($p.ExitCode -ne 0 -or !(Select-String -LiteralPath $stdout -SimpleMatch 'PANEL PROBE PASS')) {
        throw "Transport probe failed. See $stdout."
    }
}

$fixed = Join-Path $run 'Front_180_TB.mp4'
Copy-Item -LiteralPath (Join-Path $V2 'Front_180_TB.mp4') -Destination $fixed
$visual = @(
    (Cue wait 'file=Front_180_TB.mp4')
    (Cue wait 'paused=true')
    (Cue wait 'visible=true')
    (Cue idle '' .5 45)
    (Cue capture-fixed '21-after.png')
    (Cue direct B)
    (Cue wait 'visible=false')
    (Cue wait 'hint=false')
    (Cue capture-fixed '21-reference.png')
    (Cue direct A)
    (Cue wait 'paused=false')
    (Cue direct B)
    (Cue wait 'visible=true')
    (Cue capture-fixed '23-transport-while-playing.jpg')
    (Cue direct B)
    (Cue wait 'visible=false')
    (Cue wait 'status=Ended')
    (Cue wait 'hint=true')
    (Cue wait 'hint=false')
    (Cue pass)
)
Invoke-Probe 'visual' $fixed $visual

$stereo = Join-Path $run 'Approach_180_SBS.mp4'
Copy-Item -LiteralPath (Join-Path $V1 'Approach_180_SBS.mp4') -Destination $stereo
$comfort = @(
    (Cue wait 'file=Approach_180_SBS.mp4')
    (Cue wait 'paused=true')
    (Cue wait 'page=Player')
    (Cue wait 'comfort=true')
    (Cue click comfort)
    (Cue wait 'comfort=false')
    (Cue click options)
    (Cue wait 'page=View')
    (Cue click 'comfort-toggle')
    (Cue wait 'comfort=true')
    (Cue wait 'comfort-output=false')
    (Cue capture '24-comfort-pass-through.jpg')
    (Cue direct Y)
    (Cue wait 'comfort=false')
    (Cue direct Y)
    (Cue wait 'comfort=true')
    (Cue click 'comfort-toggle')
    (Cue wait 'comfort=false')
    (Cue click 'comfort-toggle')
    (Cue wait 'comfort=true')
    (Cue click back)
    (Cue wait 'page=Player')
    (Cue drag seek .65 8)
    (Cue wait 'position=9')
    (Cue click play)
    (Cue wait 'visible=false')
    (Cue wait 'comfort-output=true')
    (Cue direct B)
    (Cue wait 'page=Player')
    (Cue capture-fixed '25-transport-corrected.jpg')
    (Cue click comfort)
    (Cue wait 'comfort=false')
    (Cue wait 'comfort-output=false')
    (Cue click comfort)
    (Cue wait 'comfort=true')
    (Cue wait 'comfort-output=true')
    (Cue click options)
    (Cue wait 'page=View')
    (Cue click 'projection-VR360')
    (Cue wait 'comfort=false')
    (Cue wait 'comfort-output=false')
    (Cue click 'projection-VR180')
    (Cue wait 'projection=VR180')
    (Cue direct Y)
    (Cue wait 'comfort=false')
    (Cue click back)
    (Cue wait 'page=Player')
    (Cue click comfort)
    (Cue wait 'comfort=true')
    (Cue click comfort)
    (Cue wait 'comfort=false')
    (Cue reopen-source)
    (Cue wait 'reopened=true')
    (Cue wait 'comfort=false')
    (Cue wait 'comfort-output=false')
    (Cue direct Y)
    (Cue wait 'comfort=true')
    (Cue pass)
)
Invoke-Probe 'comfort' $stereo $comfort "--loop --comfort-plugin `"$plugin`""
