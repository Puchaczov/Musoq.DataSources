[CmdletBinding(DefaultParameterSetName='Preview')]
param(
    [string]$Selection = 'All',
    [string]$Branch,
    [string]$ExpectedSha,
    [string]$Repository = 'Puchaczov/Musoq.DataSources',
    [Parameter(ParameterSetName='Publish',Mandatory)] [switch]$Publish,
    [Parameter(ParameterSetName='Preview')] [switch]$DryRun,
    [switch]$FailIfExisting,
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
if ($run.conclusion -ne 'success') { throw "Batch $id concluded $($run.conclusion)." }
if ($Publish) {
    $folder = Join-Path (Get-ReleaseRepositoryRoot) ".artifacts/publication/$id"
    gh run download $id --repo $Repository --name "publication-receipt-$($run.run_attempt)" --dir $folder
    if ($LASTEXITCODE) { throw "Missing verification receipt for $id." }
    $receipt = Get-Content "$folder/publication-complete.json" -Raw | ConvertFrom-Json -AsHashtable
    if ($receipt.sha -cne $sha -or $receipt.batch -ne $id -or !$receipt.registrySHA256 -or
        $receipt.packages.Count -ne $selected.Count) { throw 'Publication receipt mismatch.' }
    foreach ($release in $selected) {
        if ($receipt.packages[$release.tag].status -ne 'Verified') { throw "Unverified $($release.tag)." }
    }
    Write-Host "Verified receipt in $folder"
} else { Write-Host "Dry run $id succeeded." }
