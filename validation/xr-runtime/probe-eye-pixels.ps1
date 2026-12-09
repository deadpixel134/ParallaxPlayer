[CmdletBinding(DefaultParameterSetName='Parent')]
param(
    [Parameter(Mandatory,ParameterSetName='Parent')][string]$Player,
    [Parameter(Mandatory,ParameterSetName='Parent')][string]$Media,
    [Parameter(Mandatory,ParameterSetName='Parent')][string]$RuntimeManifest,
    [Parameter(Mandatory,ParameterSetName='Parent')][string]$LayerDirectory,
    [Parameter(Mandatory,ParameterSetName='Parent')][string]$OutputDirectory,
    [Parameter(Mandatory,ParameterSetName='Parent')][string]$Cues,
    [Parameter(ParameterSetName='Parent')][ValidateRange(1,800)][int]$Frame=160,
    [Parameter(ParameterSetName='Parent')][ValidateRange(4,20)][int]$Seconds=6,
    [Parameter(Mandatory,ParameterSetName='Child')][string]$BrokerRequest
)
$ErrorActionPreference='Stop'
$layerName='XR_APILAYER_PARALLAX_eye_capture'

if ($PSCmdlet.ParameterSetName -eq 'Child') {
    $request=Get-Content -Raw -LiteralPath $BrokerRequest | ConvertFrom-Json
    $out=Split-Path -Parent $BrokerRequest
    try {
        $integrity=[regex]::Match((whoami /groups | Out-String),'S-1-16-(\d+)').Value
        if ($integrity -ne 'S-1-16-8192') { throw "Expected Explorer's medium integrity, saw $integrity." }
        $info=[Diagnostics.ProcessStartInfo]::new($request.player)
        $info.WorkingDirectory=Split-Path -Parent $request.player
        $info.UseShellExecute=$false
        $info.CreateNoWindow=$true
        $info.RedirectStandardOutput=$true
        $info.RedirectStandardError=$true
        $info.Environment['XR_RUNTIME_JSON']=$request.manifest
        $info.Environment['XR_API_LAYER_PATH']=$request.layers
        $info.Environment['XR_ENABLE_API_LAYERS']=$layerName
        $info.Environment['PARALLAX_EYE_DIR']=$out
        $info.Environment['PARALLAX_EYE_FRAME']=[string]$request.frame
        foreach ($arg in @('--xr-only','--seconds',[string]$request.seconds,'--file',$request.media,
                            '--profile',(Join-Path $out 'profile'),'--log',(Join-Path $out 'events.jsonl'),
                            '--fixture-markers','--script',$request.cues)) {
            $info.ArgumentList.Add($arg)
        }
        $process=[Diagnostics.Process]::Start($info)
        try {
            $stdout=$process.StandardOutput.ReadToEndAsync()
            $stderr=$process.StandardError.ReadToEndAsync()
            $timeout=!$process.WaitForExit(35000)
            if ($timeout) { $process.Kill(); $process.WaitForExit() }
            $log=($stdout.Result+$stderr.Result) -replace '\x1b\[[0-9;]*m',''
            Set-Content -LiteralPath (Join-Path $out 'console.txt') -Value $log
            [ordered]@{
                integrity=$integrity
                exit=$process.ExitCode
                timeout=$timeout
                runtime=@($log -split '\r?\n' | Where-Object {$_ -match 'Found OpenXR runtime|XR_ERROR|ignored due to running'})
                submittedManifest=(Test-Path -LiteralPath (Join-Path $out 'submitted.csv') -PathType Leaf)
            } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $out 'result.json')
        } finally {
            $process.Dispose()
        }
    } catch {
        @{ brokerError=$_.Exception.Message } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $out 'result.json')
    }
    return
}

$exe=(Resolve-Path -LiteralPath $Player).Path
$clip=(Resolve-Path -LiteralPath $Media).Path
$manifest=(Resolve-Path -LiteralPath $RuntimeManifest).Path
$layers=(Resolve-Path -LiteralPath $LayerDirectory).Path
$cue=(Resolve-Path -LiteralPath $Cues).Path
$config=Join-Path (Split-Path -Parent $manifest) 'config/sim_core_configuration.json'
if ((Split-Path -Leaf $exe) -ne 'ParallaxPlayer.exe' -or
    (Split-Path -Leaf $manifest) -ne 'meta_openxr_simulator.json' -or
    !(Select-String -LiteralPath $config -Pattern '"disable_interop"\s*:\s*true' -Quiet)) {
    throw 'Use a private Parallax publish copy and a private Meta manifest with disable_interop enabled.'
}
if (Test-Path -LiteralPath $OutputDirectory) { throw 'Use a fresh output directory.' }
$out=(New-Item -ItemType Directory -Path $OutputDirectory).FullName
$hashes=[ordered]@{}
$publish=Split-Path -Parent $exe
foreach ($path in @($exe,(Join-Path $publish 'ParallaxPlayer.dll'),(Join-Path $publish 'Assets/video.hlsl.sks'),
                    (Join-Path $publish 'parallax_comfort.dll'),$clip,$cue,$manifest,$config,
                    (Join-Path (Split-Path -Parent $manifest) 'SIMULATOR.dll'),
                    (Join-Path $layers 'ParallaxEyeCapture.dll'),(Join-Path $layers "$layerName.json"))) {
    $hashes[(Split-Path -Leaf $path)]=(Get-FileHash -LiteralPath $path).Hash.ToLowerInvariant()
}
$hashes | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $out 'inputs.json')
$requestPath=Join-Path $out 'request.json'
@{ player=$exe; media=$clip; manifest=$manifest; layers=$layers; cues=$cue; seconds=$Seconds; frame=$Frame } |
    ConvertTo-Json | Set-Content -LiteralPath $requestPath

$shell=New-Object -ComObject Shell.Application
[int]$hwnd=0
$desktop=$shell.Windows().FindWindowSW(0,0,8,[ref]$hwnd,1)
if (!$desktop) { throw 'Explorer desktop broker is unavailable.' }
$arguments='-NoProfile -File "{0}" -BrokerRequest "{1}"' -f $PSCommandPath,$requestPath
$desktop.Document.Application.ShellExecute((Join-Path $PSHOME 'pwsh.exe'),$arguments,$out,'open',0)
$resultPath=Join-Path $out 'result.json'
$wait=[Diagnostics.Stopwatch]::StartNew()
while (!(Test-Path -LiteralPath $resultPath) -and $wait.Elapsed.TotalSeconds -lt 48) {
    Start-Sleep -Milliseconds 200
}
if (!(Test-Path -LiteralPath $resultPath)) { throw 'No result from the Explorer broker.' }
$result=Get-Content -Raw -LiteralPath $resultPath
$result
$status=$result | ConvertFrom-Json
if ($status.brokerError -or $status.exit -ne 0 -or !$status.submittedManifest) {
    throw 'The process did not return a successful stereo capture.'
}
