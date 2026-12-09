param(
    [Parameter(Mandatory)][string]$Baseline,
    [Parameter(Mandatory)][string]$AfterSubmit,
    [Parameter(Mandatory)][string]$Output,
    [string]$Load = "$env:TEMP/ParallaxPlayer-acceptance-v2-final/Load_5.7K60_180_SBS.mp4"
)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Path $Output | Out-Null
$players = @{ baseline = $Baseline; after = $AfterSubmit }
for ($pair = 0; $pair -lt 6; $pair++) {
    $order = if (($pair % 2) -eq 0) { 'baseline', 'after' } else { 'after', 'baseline' }
    foreach ($variant in $order) {
        $prefix = Join-Path $Output "$pair-$variant"
        & $players[$variant] --simulator --fixture-markers --file $Load --seconds 2.2 --profile "$prefix-profile" --log "$prefix.jsonl" > "$prefix-console.txt"
        if ($LASTEXITCODE) { throw "$variant exited with $LASTEXITCODE" }
    }
}
