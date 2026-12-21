#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string[]]$Revision,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ValidateRange(64,1000000)][int]$Size = 4096,
    [ValidateRange(1,10)][int]$Rounds = 3,
    [string]$OriginalExport,
    [string]$Prefix = '',
    [switch]$VerifyOnly
)
$ErrorActionPreference = 'Stop'
if ($Size % 4) { throw 'Size must be a multiple of four.' }
$root = (Resolve-Path "$PSScriptRoot/../..").Path
$out = (New-Item -ItemType Directory $OutputDirectory).FullName
$data = (New-Item -ItemType Directory "$out/inputs").FullName
$repo = (New-Item -ItemType Directory "$data/history").FullName
$original = [bool]$OriginalExport
if ($original) { Copy-Item -LiteralPath $OriginalExport -Destination "$data/otel100k.csv" }
Copy-Item "$PSScriptRoot/ProviderProbe/*.sql" $data
function Invoke-FixtureGit {
    git -C $repo -c user.name=Fixture -c user.email=fixture@example.invalid -c commit.gpgSign=false -c core.autocrlf=false @args
    if ($LASTEXITCODE) { throw "Fixture git $args failed" }
}
$previous = $env:GIT_COMMITTER_DATE
$authorDate = $env:GIT_AUTHOR_DATE
try {
    Invoke-FixtureGit init -q -b main
    foreach ($i in 1..4) {
        $env:GIT_AUTHOR_DATE = $env:GIT_COMMITTER_DATE = "2024-01-0$($i)T00:00:00Z"
        [IO.File]::WriteAllText("$repo/file.txt", "version $i" + [char]10)
        Invoke-FixtureGit add file.txt
        Invoke-FixtureGit commit -q -m "revision $i"
    }
    Invoke-FixtureGit rev-list HEAD | Set-Content "$data/history.txt"
    Invoke-FixtureGit diff --no-color HEAD~1 HEAD | Set-Content "$data/patch.txt"
} finally { $env:GIT_COMMITTER_DATE = $previous; $env:GIT_AUTHOR_DATE = $authorDate }

$projects = 'AsyncRowsSource','Tests.Common','Git','Search','Json','SeparatedValues'
$paths = @('Directory.Build.props','Directory.Build.targets','global.json','LICENSE','Shared') +
    @($projects | ForEach-Object { "Musoq.DataSources.$_" })
$builds = foreach ($ref in $Revision) {
    $id = git -C $root rev-parse --verify --end-of-options "$ref^{commit}"
    if ($LASTEXITCODE -or $id -notmatch '^[0-9a-f]{40}$') { throw $ref }
    $dir = (New-Item -ItemType Directory "$out/$id").FullName
    git -C $root archive --format=tar "--output=$dir/source.tar" $id -- @paths
    if ($LASTEXITCODE) { throw "Cannot archive $id" }
    tar -xf "$dir/source.tar" -C $dir
    if ($LASTEXITCODE) { throw "Cannot extract $id" }
    Copy-Item "$PSScriptRoot/ProviderProbe" "$dir/probe" -Recurse
    Copy-Item "$dir/probe/Probe.csproj.in" "$dir/probe/Probe.csproj"
    dotnet build "$dir/probe" -c Release --nologo -v:q *> "$dir/build.log"
    if ($LASTEXITCODE) { throw "See $dir/build.log" }
    $assets = Get-Content "$dir/probe/obj/project.assets.json" -Raw | ConvertFrom-Json -AsHashtable -Depth 100
    $core = ([xml](Get-Content "$dir/Directory.Build.props" -Raw)).Project.PropertyGroup.MusoqTypedCoreVersion | Where-Object { $_ }
    $resolved = @($assets.libraries.Keys | Sort-Object)
    foreach ($pkg in 'Parser','Converter','Plugins','Schema','Evaluator') {
        if ("Musoq.$pkg/$core" -notin $resolved) { throw "Unexpected $pkg for $id" }
    }
    [pscustomobject]@{Commit=$id;Core=$core;Directory=$dir;Packages=$resolved}
}

$oldWorkers = $env:DOTNET_PROCESSOR_COUNT
Push-Location $data
try {
    $env:DOTNET_PROCESSOR_COUNT = '1'
    $list = @($builds)
    dotnet "$($list[0].Directory)/probe/bin/Release/net10.0/Probe.dll" $Size $original generate
    if ($LASTEXITCODE) { throw 'Fixture generation failed' }
    $files = @(Get-ChildItem -File -Recurse | Where-Object FullName -NotMatch '[\\/]\.git[\\/]' | Get-FileHash)
    $passes = if ($VerifyOnly) {0} else {10}
    if ($VerifyOnly) { $Rounds = 1 }
    [ordered]@{
        Revisions=$list; Inputs=$files; Original=$original; Size=$Size; Rounds=$Rounds; Samples=$passes
        Prefix=$Prefix; VerifyOnly=$VerifyOnly.IsPresent; Sdk=(dotnet --version); Runtime=(dotnet --list-runtimes)
        Processors=$env:DOTNET_PROCESSOR_COUNT; Platform=[Environment]::OSVersion.VersionString
        Affinity=if ($IsMacOS) {'default'} else {[Diagnostics.Process]::GetCurrentProcess().ProcessorAffinity.ToString()}
        Cache='Fresh process per round, warm filesystem, unique discovery paths'
        Probe=(Get-ChildItem "$PSScriptRoot/ProviderProbe" -File | Get-FileHash)
    } | ConvertTo-Json -Depth 7 | Set-Content "$out/manifest.json"
    for ($round=0; $round -lt $Rounds; $round++) {
        for ($i=0; $i -lt $list.Count; $i++) {
            $build = $list[($i + $round) % $list.Count]
            $log = "$($build.Directory)/round-$round"
            Write-Host "$($build.Commit) round $round"
            dotnet "$($build.Directory)/probe/bin/Release/net10.0/Probe.dll" $Size $original $passes "$log.jsonl" $Prefix *> "$log.log"
            if ($LASTEXITCODE) { throw "See $log.log" }
            $verified = @(Get-Content "$log.jsonl" | ConvertFrom-Json | Where-Object phase -EQ 'verified')
            if (!$Prefix -and $verified.Count -ne 20) { throw "Incomplete provider coverage in $log" }
            $results = $verified | Select-Object Name, rows, hash | ConvertTo-Json -Compress
            if ($round -eq 0 -and $i -eq 0) { $reference = $results }
            elseif ($reference -cne $results) { throw "Different verified results in $log" }
        }
    }
} finally { Pop-Location; $env:DOTNET_PROCESSOR_COUNT = $oldWorkers }
if (!$VerifyOnly) { & "$PSScriptRoot/Summarize-Providers.ps1" -Directory $out }
