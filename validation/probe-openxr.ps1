[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Player,
    [Parameter(Mandatory)][string]$RuntimeManifest,
    [Parameter(Mandatory)][string]$Media,
    [Parameter(Mandatory)][string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath $Player).Path
$manifest = (Resolve-Path -LiteralPath $RuntimeManifest).Path
$clip = (Resolve-Path -LiteralPath $Media).Path
if (Test-Path -LiteralPath $OutputDirectory) { throw 'Choose a new output directory.' }
$out = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$info = [Diagnostics.ProcessStartInfo]::new($exe)
$info.UseShellExecute = $false
$info.CreateNoWindow = $true
$info.WindowStyle = 'Hidden'
$info.RedirectStandardOutput = $true
$info.RedirectStandardError = $true
$info.Environment['XR_RUNTIME_JSON'] = $manifest
$info.WorkingDirectory = Split-Path $exe
foreach ($arg in @('--xr-only','--seconds','5','--file',$clip,'--profile',"$out/profile",'--log',"$out/events.jsonl")) {
    $info.ArgumentList.Add($arg)
}
$p = [Diagnostics.Process]::Start($info)
try {
    $stdout = $p.StandardOutput.ReadToEndAsync()
    $stderr = $p.StandardError.ReadToEndAsync()
    $timedOut = !$p.WaitForExit(45000)
    if ($timedOut) { $p.Kill(); $p.WaitForExit() }
    $console = ($stdout.Result + $stderr.Result) -replace '\x1b\[[0-9;]*m',''
    $console | Set-Content -LiteralPath "$out/console.txt"
    $events = if (Test-Path "$out/events.jsonl") { @(Get-Content "$out/events.jsonl" | ConvertFrom-Json) }
    $selection = @($console -split '\r?\n' | Where-Object { $_ -match 'Found OpenXR runtime|XR_ERROR|ignored due to running' })
    $result = [ordered]@{
        manifest = $manifest
        executable = $exe
        exit = $p.ExitCode
        timeout = $timedOut
        selection = $selection
        display = @($events | Where-Object kind -eq 'display' | ForEach-Object { $_.data })
        video = @($events | Where-Object kind -eq 'first-scene-frame' | ForEach-Object { $_.data })
    }
    $result | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath "$out/result.json"
    exit $p.ExitCode
} finally {
    $p.Dispose()
}
