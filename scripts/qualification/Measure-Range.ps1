[CmdletBinding()]
param(
    [Parameter(Mandatory)][string[]] $Revision,
    [Parameter(Mandatory)][string] $OutputDirectory,
    [ValidateRange(1, 10)][int] $Rounds = 3,
    [switch] $WithSettings
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../..").Path
$out = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$sources = foreach ($ref in $Revision) {
    $id = git -C $root rev-parse --verify --end-of-options "$ref^{commit}"
    if ($LASTEXITCODE -or $id -notmatch '^[a-f0-9]{40}$') { throw "Invalid revision $ref" }
    $dir = (New-Item -ItemType Directory -Path "$out/$id").FullName
    git -C $root archive --format=tar "--output=$dir/source.tar" $id -- Directory.Build.props Directory.Build.targets global.json LICENSE Musoq.DataSources.System Musoq.DataSources.Tests.Common Musoq.DataSources.System.Tests
    if ($LASTEXITCODE) { throw "Archive failed for $id" }
    tar -xf "$dir/source.tar" -C $dir
    if ($LASTEXITCODE) { throw "Extraction failed for $id" }
    $project = "$dir/Musoq.DataSources.System.Tests"
    Copy-Item "$root/Musoq.DataSources.System.Tests/RangeCharacterization.cs" $project -Force
    dotnet build $project -c Release --nologo -v:q *> "$dir/build.log"
    if ($LASTEXITCODE) { throw "Build failed for $id" }
    [pscustomobject]@{ Id=$id; Project=$project; Directory=$dir }
}

$oldSettings = $env:MUSOQ_MEASURE_RANGE_SETTINGS
$previous = $env:MUSOQ_MEASURE_RANGE
try {
    $env:MUSOQ_MEASURE_RANGE_SETTINGS = if ($WithSettings) { '1' } else { '0' }
    $env:MUSOQ_MEASURE_RANGE = '1'
    $records = for ($round = 0; $round -lt $Rounds; $round++) {
        for ($i = 0; $i -lt $Revision.Length; $i++) {
            $source = @($sources)[($round + $i) % $Revision.Length]
            $log = "$($source.Directory)/round-$round.log"
            dotnet test $source.Project -c Release --no-build --filter FullyQualifiedName~RangeCharacterization --logger 'console;verbosity=detailed' *> $log
            if ($LASTEXITCODE) { throw "Range probe failed. See $log" }
            $samples = @(Get-Content $log | Where-Object { $_ -match '^\s*range,' })
            if ($samples.Count -ne 45) { throw "Incomplete samples in $log" }
            foreach ($sample in $samples) {
                $label,$rows,$pass,$first,$elapsed,$bytes,$compile,$peak = $sample.Trim().Split(',')
                if ([int]$pass -lt 5) { continue }
                [pscustomobject]@{
                    Settings=$WithSettings.IsPresent; Commit=$source.Id; Round=$round; Rows=$rows; Pass=$pass
                    FirstTicks=$first; TotalTicks=$elapsed; AllocatedBytes=$bytes
                    CompileTicks=$compile; ProcessPeakBytes=$peak
                }
            }
        }
    }
    $records | Export-Csv "$out/samples.csv" -NoTypeInformation
} finally {
    $env:MUSOQ_MEASURE_RANGE = $previous
    $env:MUSOQ_MEASURE_RANGE_SETTINGS = $oldSettings
}
