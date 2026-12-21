[CmdletBinding(DefaultParameterSetName='Preview')]
param(
    [string]$Selection = 'All',
    [string]$Branch,
    [string]$ExpectedSha,
    [string]$Repository = 'Puchaczov/Musoq.DataSources',
    [Parameter(ParameterSetName='Publish',Mandatory)] [switch]$Publish,
    [Parameter(ParameterSetName='Preview')] [switch]$DryRun,
    [switch]$FailIfExisting,
    [string]$OutputRoot=(Join-Path $PSScriptRoot '../../.artifacts/publication'),
    [ValidatePattern('^[1-9][0-9]*$')] [string]$ResumeRunId
)

. "$PSScriptRoot/Release.Common.ps1"
. "$PSScriptRoot/Qualification.ps1"
if (!(Test-ValidRepository $Repository)) { throw 'Expected owner/repository.' }
if (!$Branch) { $Branch = git -C "$PSScriptRoot/../.." branch --show-current }
$sha = Get-CandidateSha
if (!$ExpectedSha) { $ExpectedSha = $sha }
Assert-DispatchIdentity $sha $ExpectedSha $Branch 'branch' $sha (!$Publish)
$selected = @(& "$PSScriptRoot/Resolve-BatchRelease.ps1" -Selection $Selection -Json | ConvertFrom-Json)
Write-Host "Candidate $Repository $Branch at $sha. Publish = $([bool]$Publish)"
$selected | Format-Table tag, channel, publishToNuGet | Out-Host
Assert-ReleaseTip $Repository $Branch $sha
$build = Wait-ReleaseBuild $Repository $sha $Branch $selected
Write-Host "Qualified Build $($build.id) attempt $($build.attempt)"
Assert-ReleaseTip $Repository $Branch $sha
$payload = @{ ref=$Branch; inputs=@{
    selection=$Selection; expected_sha=$sha; dry_run=(!$Publish); skip_existing=(!$FailIfExisting)
    resume_run_id=[string]$ResumeRunId
} }
$reply = $payload | ConvertTo-Json -Compress | gh api -X POST -H 'X-GitHub-Api-Version: 2026-03-10' `
    "repos/$Repository/actions/workflows/release-datasources-batch.yml/dispatches" --input -
if ($LASTEXITCODE -or !$reply) { throw 'Dispatch unconfirmed. Inspect Actions before repeating.' }
$id = ($reply | ConvertFrom-Json).workflow_run_id
if (!$id) { throw 'No workflow run identifier returned. Check Actions before repeating.' }
Write-Host "https://github.com/$Repository/actions/runs/$id"
$deadline = [DateTimeOffset]::UtcNow.AddHours(5)
do {
    $response = gh api "repos/$Repository/actions/runs/$id"
    if ($LASTEXITCODE) { throw "Cannot inspect batch $id." }
    $run = $response | ConvertFrom-Json
    Assert-BatchRun $run $Repository $sha $Branch
    if ($run.status -eq 'completed') { break }
    if ([DateTimeOffset]::UtcNow -gt $deadline) { throw "Batch $id has not completed." }
    Start-Sleep -Seconds 15
} while ($true)
if ($run.conclusion -ne 'success') {
    if ($Publish) {
        $folder = Join-Path $OutputRoot $id
        gh run download $id --repo $Repository --name "publication-receipt-$($run.run_attempt)" --dir $folder
        if ($LASTEXITCODE) { Write-Warning 'Recovery receipt unavailable. Inspect remote state before retrying.' }
    }
    throw "Batch $id concluded $($run.conclusion)."
}
if (!$Publish) {
    Write-Host "Dry run $id succeeded."
    return
}

try {
    & "$PSScriptRoot/Verify-ReleaseBatch.ps1" -RunId $id -Repository $Repository -ExpectedSha $sha `
        -ExpectedTags $selected.tag -OutputRoot $OutputRoot
} catch {
    Write-Warning "Hosted batch succeeded. Resume local verification with Verify-ReleaseBatch.ps1 -RunId $id -Repository $Repository -OutputRoot '$OutputRoot'."
    throw
}
