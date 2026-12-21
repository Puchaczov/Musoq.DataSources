[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidateSet('Qualify','Prepare','Publish')] [string]$Stage,
    [string]$ArtifactRoot = (Join-Path $PSScriptRoot '../../.artifacts')
)
. "$PSScriptRoot/Publication.ps1"
. "$PSScriptRoot/Qualification.ps1"
$repo = $env:GITHUB_REPOSITORY
$branch = $env:GITHUB_REF_NAME
$sha = $env:GITHUB_SHA
$dry = [bool]::Parse($env:BATCH_DRY_RUN)
$skip = [bool]::Parse($env:BATCH_SKIP_EXISTING)
$resume = $env:BATCH_RESUME
if ($env:GITHUB_EVENT_NAME -cne 'workflow_dispatch' -or ($dry -and $Stage -eq 'Publish')) {
    throw 'Only an explicit production dispatch can publish.'
}
Assert-DispatchIdentity $sha $env:BATCH_EXPECTED_SHA $branch $env:GITHUB_REF_TYPE (Get-CandidateSha) $dry
if (!$env:BATCH_SELECTION.Trim()) { throw 'Specify All or a selection.' }
$selection = @(& "$PSScriptRoot/Resolve-BatchRelease.ps1" -Selection $env:BATCH_SELECTION -Json | ConvertFrom-Json)
$selection | Format-Table tag, channel, publishToNuGet | Out-Host
Assert-ReleaseTip $repo $branch $sha
$build = Wait-ReleaseBuild $repo $sha $branch $selection -TimeoutSeconds 0
if ($Stage -eq 'Qualify') { return }
$directory = Join-Path $ArtifactRoot 'release'
$work = Join-Path $ArtifactRoot 'verification'
New-Item -ItemType Directory -Force $directory,$work | Out-Null
$context = @{
    repository=$repo;branch=$branch;sha=$sha;build=$build;run=$env:GITHUB_RUN_ID
    all=($env:BATCH_SELECTION.Trim() -eq 'All');skip=$skip;resume=$resume
    directory=$directory;work=$work;selection=$selection
}

if ($resume) {
    if ($resume -cnotmatch '^[1-9][0-9]*$') { throw 'Invalid resume_run_id.' }
    $run = Get-RepositoryResource $repo "actions/runs/$resume"
    Assert-BatchRun $run $repo $sha $branch
    if ($run.status -ne 'completed') { throw 'Cannot resume an active batch.' }
    $evidence = Join-Path $work "source-$resume"
    gh run download $resume --repo $repo --name "publication-receipt-$($run.run_attempt)" --dir $evidence
    if ($LASTEXITCODE) { throw 'Original upload evidence unavailable. Reconcile before recovery.' }
    $file = if (Test-Path "$evidence/publication-submitted.json") { 'publication-submitted.json' } else { 'publication-partial.json' }
    $prior = Get-Content "$evidence/$file" -Raw | ConvertFrom-Json -AsHashtable
    if ($prior.schemaVersion -ne 2 -or $prior.repository -ne $repo -or $prior.batch -ne $resume -or
        $prior.attempt -ne $run.run_attempt -or $prior.sha -cne $sha -or $prior.branch -cne $branch -or
        ($prior.packages.Keys -join ',') -cne ($selection.tag -join ',')) { throw 'Invalid original upload evidence.' }
    $context.previous=$prior
}

if ($Stage -eq 'Prepare') {
    $packed = @()
    $previous = $null
    if ($resume) {
        gh run download $resume --repo $repo --name "datasource-batch-$($run.run_attempt)" --dir $directory
        if ($LASTEXITCODE) { throw 'Original artifacts unavailable. Review partial publication before recovery.' }
        $previous = Read-ReleaseBundle $directory $selection $sha $context.previous.bundleSHA256
    }
    # Dry runs exercise all selected artifacts, including already published versions.
    if (!$dry -or $resume) { $plan = @(Get-PublicationPlan $context $previous) }
    foreach ($release in $selection) {
        $tag = $release.tag
        $folder = Join-Path $directory $tag
        if ($resume) {
            if (!@($previous.items | Where-Object { $_.tag -ceq $tag -and $_.manifestSha256 }).Count) { continue }
        } else {
            if (!$dry -and !@($plan | Where-Object { $_.release.tag -ceq $tag -and $_.action -eq 'Publish' }).Count) { continue }
            & "$PSScriptRoot/Pack-Release.ps1" -Tag $tag -OutputPath $folder -NoRestore
        }
        & "$PSScriptRoot/Test-ReleaseSmoke.ps1" -Tag $tag -ArtifactDirectory $folder
        $packed += $tag
    }
    $digest = Write-ReleaseBundle $directory $selection $packed $sha
    "digest=$digest" >> $env:GITHUB_OUTPUT
    $needsKey = !$dry -and @($plan | Where-Object { $_.uploads.Values -contains 'Pending' }).Count -gt 0
    "requires_nuget=$($needsKey.ToString().ToLowerInvariant())" >> $env:GITHUB_OUTPUT
    return
}

$context.digest = $env:BATCH_DIGEST
if ($resume -and $context.previous.bundleSHA256 -cne $context.digest) { throw 'Recovery bundle changed.' }
$bundle = Read-ReleaseBundle $directory $selection $sha $context.digest
foreach ($item in $bundle.items) {
    if ($item.manifestSha256) {
        & "$PSScriptRoot/Test-ReleaseSmoke.ps1" -Tag $item.tag -ArtifactDirectory (Join-Path $directory $item.tag)
    }
}
Assert-ReleaseTip $repo $branch $sha
Invoke-PublicationBatch $context $bundle
