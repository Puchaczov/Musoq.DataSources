[CmdletBinding()]
param([Parameter(Mandatory)][string]$Directory)
$ErrorActionPreference = 'Stop'
$manifest = Get-Content "$Directory/manifest.json" -Raw | ConvertFrom-Json
function Get-Median($ordered) {
    $n = $ordered.Count
    if ($n) { return ($ordered[[math]::Floor(($n-1)/2)] + $ordered[[math]::Floor($n/2)]) / 2 }
}
$summary = foreach ($build in $manifest.Revisions) {
    $samples = foreach ($round in 0..($manifest.Rounds-1)) {
        Get-Content "$Directory/$($build.Commit)/round-$round.jsonl" |
            ConvertFrom-Json | Where-Object pass -GE 0
    }

    foreach ($group in $samples | Group-Object Name,phase) {
        $case = $group.Group[0]
        if ($case.phase -eq 'verified') { continue }
        $expected = if ($case.phase -eq 'initial-prepare') {$manifest.Rounds} else {$manifest.Rounds * $manifest.Samples}
        if ($group.Count -ne $expected) { throw "Incomplete sample set for $($group.Name)" }
        $ticks = @($group.Group | Where-Object { $null -ne $_.ticks } | ForEach-Object ticks | Sort-Object)
        $bytes = @($group.Group | Where-Object { $null -ne $_.bytes } | ForEach-Object bytes | Sort-Object)
        if (!$ticks.Count -and ($case.phase -ne 'first' -or $case.rows -ne 0)) { throw $group.Name }
        [pscustomobject]@{
            Commit=$build.Commit; Core=$build.Core; Name=$case.Name; Phase=$case.phase
            Samples=$ticks.Count; Rows=$case.rows; MedianTicks=Get-Median $ticks
            Q1Ticks=if ($ticks.Count) {$ticks[[math]::Floor($ticks.Count/4)]}
            Q3Ticks=if ($ticks.Count) {$ticks[[math]::Floor(3*$ticks.Count/4)]}
            AllocatedBytes=Get-Median $bytes
        }
    }
}
$summary | Export-Csv "$Directory/summary.csv" -NoTypeInformation
