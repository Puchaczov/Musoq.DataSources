$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/Qualification.ps1"
function Assert-Rejected([scriptblock]$Check) {
    try { & $Check } catch { return }
    throw "Unexpected acceptance of $Check"
}
$sha = 'a' * 40
$branch = 'release/17.2.1'
$alpha = @{channel='alpha'}
$stable = @{channel='stable'}
Assert-ReleaseBranch main $alpha
foreach ($suffix in 'alpha.1','beta.12','rc.1') { Assert-ReleaseBranch "release/18.0.0-$suffix" $alpha }
foreach ($invalid in 'release/core-17.2.1','release/test','release/01.2.3','release/18.0.0-beta') {
    Assert-Rejected { Assert-ReleaseBranch $invalid $alpha }
}
Assert-Rejected { Assert-ReleaseBranch main @($alpha,$stable) }
foreach ($channel in 'stable','beta','preview','rc') {
    Assert-Rejected { Assert-ReleaseBranch main @{channel=$channel} }
}
Assert-Rejected { Assert-ReleaseBranch feature/test $alpha }
$run = @{id=16;run_attempt=2;head_sha=$sha;head_branch=$branch;event='push';path='.github/workflows/dotnetcore.yml'
    status='completed';conclusion='success';jobs=@(
        @{name='Build (windows-latest)';status='completed';conclusion='success'},
        @{name='Build (ubuntu-latest)';status='completed';conclusion='success'})}
function Check-Decision($Changes, $Expected) {
    $copy=$run.Clone()
    foreach ($key in $Changes.Keys) { $copy[$key]=$Changes[$key] }
    $decision=Get-BuildDecision $sha $branch @($copy)
    if ($decision.status -ne $Expected) { throw "Expected $Expected for $($Changes|ConvertTo-Json -Compress)" }
}
Check-Decision @{} Success
foreach ($change in @(@{event='pull_request'},@{head_sha='b'*40},@{head_branch='main'},@{head_branch='v1.0.0'},@{path='other'},@{status='in_progress'})) {
    Check-Decision $change Waiting
}
foreach ($change in @(@{conclusion='failure'},@{conclusion='cancelled'},@{jobs=@($run.jobs[0])},@{jobs=@($run.jobs[0],@{name=$run.jobs[1].name;status='completed';conclusion='skipped'})})) {
    Check-Decision $change Failure
}
Assert-Rejected { Wait-ReleaseBuild example/repo $sha $branch $stable -ReadRuns {} -TimeoutSeconds 0 }
$script:reads=0
$result=Wait-ReleaseBuild example/repo $sha $branch $stable -ReadRuns { if (++$script:reads -gt 1) { $run } } -PollSeconds 0
if ($result.id -ne 16 -or $result.attempt -ne 2) { throw 'Missing qualification evidence' }

$build = Get-Content "$PSScriptRoot/../../.github/workflows/dotnetcore.yml" -Raw
foreach ($required in 'os: [windows-latest, ubuntu-latest]', 'name: Build (${{ matrix.os }})',
    'dotnet test Musoq.DataSources.sln', 'Test-PluginReleaseScripts.ps1', 'Assert-LicenseSnapshots.ps1',
    'Test-DiagnosticArtifacts.ps1', 'retention-days: 1') {
    if (!$build.Contains($required)) { throw "Build workflow missing $required" }
}
if ($build -match 'continue-on-error: true|\btags:') { throw 'Build qualification must require both branch jobs.' }
foreach ($index in 0,1) {
    $jobs = @($run.jobs[0].Clone(),$run.jobs[1].Clone())
    $jobs[$index].conclusion = 'failure'
    Check-Decision @{jobs=$jobs} Failure
}

# Exercise the same paged responses used by the dispatcher without contacting GitHub.
$fixture = $run
function gh {
    $global:LASTEXITCODE = 0
    switch -Wildcard ($args[-1]) {
        '*/workflows/dotnetcore.yml/runs?*' {
            $record = $fixture.Clone()
            $record.Remove('jobs')
            ConvertTo-Json -InputObject @(@{workflow_runs=@()}, @{workflow_runs=@($record)}) -Depth 6
        }
        '*/runs/16/jobs?*' { ConvertTo-Json -InputObject @(@{jobs=$fixture.jobs}) -Depth 6 }
        default { throw "Unexpected API call $args" }
    }
}
$evidence = Wait-ReleaseBuild example/repo $sha $branch $stable -TimeoutSeconds 0
if ($evidence.id -ne 16) { throw 'Incorrect GitHub run evidence.' }
Write-Host 'Branch qualification tests passed.'
