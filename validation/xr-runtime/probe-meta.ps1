[CmdletBinding(DefaultParameterSetName='Parent')]
param(
    [Parameter(Mandatory,ParameterSetName='Parent')][string]$Player,
    [Parameter(Mandatory,ParameterSetName='Parent')][string]$Media,
    [Parameter(Mandatory,ParameterSetName='Parent')][string]$RuntimeManifest,
    [Parameter(Mandatory,ParameterSetName='Parent')][string]$OutputDirectory,
    [Parameter(ParameterSetName='Parent')][string]$ApiLayerDirectory,
    [Parameter(ParameterSetName='Parent')][ValidateRange(4,30)][int]$Seconds=12,
    [Parameter(Mandatory,ParameterSetName='Child')][string]$BrokerRequest
)
$ErrorActionPreference='Stop'

if ($PSCmdlet.ParameterSetName -eq 'Child') {
    $request=Get-Content -Raw -LiteralPath $BrokerRequest | ConvertFrom-Json
    $out=Split-Path -Parent $BrokerRequest
    try {
        $integrity=[regex]::Match((whoami /groups | Out-String),'S-1-16-(\d+)').Value
        if ($integrity -ne 'S-1-16-8192') { throw "Expected an Explorer medium-integrity token, saw $integrity." }
        $info=[Diagnostics.ProcessStartInfo]::new($request.player)
        $info.WorkingDirectory=Split-Path -Parent $request.player
        $info.UseShellExecute=$false
        $info.CreateNoWindow=$true
        $info.RedirectStandardOutput=$true
        $info.RedirectStandardError=$true
        $info.Environment['XR_RUNTIME_JSON']=$request.manifest
        if ($request.apiLayers) {
            $info.Environment['XR_API_LAYER_PATH']=$request.apiLayers
            $info.Environment['XR_ENABLE_API_LAYERS']='XR_APILAYER_LUNARG_api_dump'
            $info.Environment['XR_API_DUMP_EXPORT_TYPE']='text'
            $info.Environment['XR_API_DUMP_FILE_NAME']=Join-Path $out 'api-dump.txt'
        }
        $trace=Join-Path $out 'events.jsonl'
        foreach ($arg in @('--xr-only','--seconds',[string]$request.seconds,'--file',$request.media,
                            '--profile',(Join-Path $out 'profile'),'--log',$trace,'--fixture-markers')) {
            $info.ArgumentList.Add($arg)
        }
        $process=[Diagnostics.Process]::Start($info)
        try {
            $stdout=$process.StandardOutput.ReadToEndAsync()
            $stderr=$process.StandardError.ReadToEndAsync()
            $timeout=!$process.WaitForExit(45000)
            if ($timeout) { $process.Kill(); $process.WaitForExit() }
            $log=($stdout.Result+$stderr.Result) -replace '\x1b\[[0-9;]*m',''
            Set-Content -LiteralPath (Join-Path $out 'console.txt') -Value $log
            [ordered]@{
                integrity=$integrity
                exit=$process.ExitCode
                timeout=$timeout
                runtime=@($log -split '\r?\n' | Where-Object {$_ -match 'Found OpenXR runtime|XR_ERROR|ignored due to running'})
            } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $out 'result.json')
        } finally {
            $process.Dispose()
        }
    } catch {
        [ordered]@{ brokerError=$_.Exception.Message } | ConvertTo-Json |
            Set-Content -LiteralPath (Join-Path $out 'result.json')
    }
    return
}

$exe=(Resolve-Path -LiteralPath $Player).Path
$clip=(Resolve-Path -LiteralPath $Media).Path
$manifest=(Resolve-Path -LiteralPath $RuntimeManifest).Path
if (Test-Path -LiteralPath $OutputDirectory) { throw 'Use a new output directory.' }
$out=(New-Item -ItemType Directory -Path $OutputDirectory).FullName
$requestPath=Join-Path $out 'request.json'
@{
    player=$exe
    media=$clip
    manifest=$manifest
    apiLayers=if ($ApiLayerDirectory) { (Resolve-Path -LiteralPath $ApiLayerDirectory).Path }
    seconds=$Seconds
} | ConvertTo-Json | Set-Content -LiteralPath $requestPath

$shell=New-Object -ComObject Shell.Application
[int]$hwnd=0
$desktop=$shell.Windows().FindWindowSW(0,0,8,[ref]$hwnd,1)
if (!$desktop) { throw 'Explorer desktop broker is unavailable.' }
$arguments='-NoProfile -File "{0}" -BrokerRequest "{1}"' -f $PSCommandPath,$requestPath
$desktop.Document.Application.ShellExecute((Join-Path $PSHOME 'pwsh.exe'),$arguments,$out,'open',0)
$result=Join-Path $out 'result.json'
$wait=[Diagnostics.Stopwatch]::StartNew()
while (!(Test-Path -LiteralPath $result) -and $wait.Elapsed.TotalSeconds -lt 55) {
    Start-Sleep -Milliseconds 250
}
if (!(Test-Path -LiteralPath $result)) { throw 'The broker did not produce a result in 55 seconds.' }
Get-Content -Raw -LiteralPath $result
