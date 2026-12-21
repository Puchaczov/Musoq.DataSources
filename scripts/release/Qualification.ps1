# Keep the qualification decision independent of GitHub transport.
function Assert-ReleaseBranch {
    param([string]$Branch, [array]$Selection)
    if (!$Selection.Count) { throw 'Empty release selection.' }
    if ($Branch -cmatch '^release/(?:0|[1-9][0-9]*)(?:\.(?:0|[1-9][0-9]*)){2}(?:-(?:alpha|beta|rc)\.[1-9][0-9]*)?$') { return }
    if ($Branch -ceq 'main' -and !@($Selection | Where-Object { $_.channel -cne 'alpha' }).Count) { return }
    throw "Branch '$Branch' is ineligible. Use release/<semver> or main for an alpha-only selection."
}

function Get-BuildDecision {
    param([string]$Sha, [string]$Branch, [array]$Runs)
    $matching = @($Runs | Where-Object {
        $_.head_sha -ceq $Sha -and $_.head_branch -ceq $Branch -and $_.event -eq 'push' -and
        $_.path -ceq '.github/workflows/dotnetcore.yml'
    } | Sort-Object { [long]$_.id } -Descending)
    if (!$matching.Count) { return @{status='Waiting'; reason='No matching branch push Build'} }
    $run = $matching[0]
    if ($run.status -ne 'completed') { return @{status='Waiting'; reason="Build $($run.id) is $($run.status)"} }
    if ($run.conclusion -ne 'success') { return @{status='Failure'; reason="Build $($run.id) concluded $($run.conclusion)"} }
    foreach ($name in 'Build (windows-latest)', 'Build (ubuntu-latest)') {
        $jobs = @($run.jobs | Where-Object name -CEQ $name)
        if ($jobs.Count -ne 1 -or $jobs[0].status -ne 'completed' -or $jobs[0].conclusion -ne 'success') {
            return @{status='Failure'; reason="Missing or unsuccessful $name in run $($run.id)"}
        }
    }
    return @{status='Success'; id=$run.id; attempt=$run.run_attempt; sha=$Sha; branch=$Branch}
}

function Get-ActionPages {
    param([string]$Uri, [string]$Field)
    $response = gh api --paginate --slurp $Uri
    if ($LASTEXITCODE) { throw "Cannot query $Uri." }
    foreach ($page in (($response -join "`n") | ConvertFrom-Json)) { $page.$Field }
}

function Get-BranchBuilds {
    param($Repository, $Sha, $Branch)
    $encoded = [uri]::EscapeDataString($Branch)
    $base = "repos/$Repository/actions"
    $runs = @(Get-ActionPages "$base/workflows/dotnetcore.yml/runs?event=push&head_sha=$Sha&branch=$encoded&per_page=100" workflow_runs)
    foreach ($run in $runs) {
        if ($run.conclusion -eq 'success') {
            $jobs = @(Get-ActionPages "$base/runs/$($run.id)/jobs?filter=latest&per_page=100" jobs)
            $run | Add-Member -NotePropertyName jobs -NotePropertyValue $jobs -Force
        }
        $run
    }
}

function Wait-ReleaseBuild {
    param([string]$Repository, [string]$Sha, [string]$Branch, [array]$Selection,
        [int]$TimeoutSeconds = 1800, [int]$PollSeconds = 15, [scriptblock]$ReadRuns = ${function:Get-BranchBuilds})
    if ($Sha -cnotmatch '^[a-f0-9]{40}$') { throw 'A full lowercase commit SHA is required.' }
    Assert-ReleaseBranch $Branch $Selection
    $until = [DateTimeOffset]::UtcNow.AddSeconds($TimeoutSeconds)
    do {
        $runs = @(& $ReadRuns $Repository $Sha $Branch)
        $decision = Get-BuildDecision $Sha $Branch $runs
        if ($decision.status -eq 'Success') { return $decision }
        if ($decision.status -eq 'Failure' -or [DateTimeOffset]::UtcNow -ge $until) {
            throw "Build qualification blocked for $Branch at $Sha. $($decision.reason)"
        }
        Write-Host "$($decision.reason). Waiting for $Branch at $Sha."
        Start-Sleep -Seconds $PollSeconds
    } while ($true)
}

function Assert-ReleaseTip($Repository, $Branch, $Sha) {
    $escaped = ($Branch.Split('/') | ForEach-Object { [uri]::EscapeDataString($_) }) -join '/'
    $tip = gh api "repos/$Repository/git/ref/heads/$escaped" --jq '.object.sha'
    if ($LASTEXITCODE -or $tip -cne $Sha) { throw "Remote branch $Branch no longer points at $Sha." }
}

function Assert-BatchRun($Run, $Repository, $Sha, $Branch) {
    if ($Run.repository.full_name -ne $Repository -or $Run.head_repository.full_name -ne $Repository -or
        $Run.head_sha -cne $Sha -or $Run.head_branch -cne $Branch -or
        $Run.event -cne 'workflow_dispatch' -or $Run.path -cne '.github/workflows/release-datasources-batch.yml') {
        throw "Run $($Run.id) does not match the requested repository, workflow, branch and SHA."
    }
}

function Assert-DispatchIdentity($Sha, $ExpectedSha, $Branch, $RefType, $Checkout, [bool]$DryRun) {
    if ($RefType -cne 'branch' -or !$Branch -or $Sha -cnotmatch '^[a-f0-9]{40}$' -or $Checkout -cne $Sha -or
        ((!$DryRun -or $ExpectedSha) -and $ExpectedSha -cne $Sha)) {
        throw 'Dispatch requires a branch and matching full expected_sha, workflow SHA and checkout.'
    }
}
