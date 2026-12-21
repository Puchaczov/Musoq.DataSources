#Requires -Version 7.3
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidatePattern('^[1-9][0-9]*$')] [string]$RunId,
    [string]$Repository = 'Puchaczov/Musoq.DataSources',
    [string]$ExpectedSha,
    [string[]]$ExpectedTags,
    [ValidateRange(1,32)] [int]$Workers=5,
    [ValidateRange(1,86400)] [int]$TimeoutSeconds=1800,
    [ValidateRange(1,600)] [int]$PollSeconds=10,
    [string]$OutputRoot=(Join-Path $PSScriptRoot '../../.artifacts/publication')
)

. "$PSScriptRoot/Verification.ps1"
if (!(Test-ValidRepository $Repository)) { throw 'Expected owner/repository.' }
$folder = (New-Item -ItemType Directory -Force (Join-Path $OutputRoot $RunId)).FullName
function Read-ActionResource($Repository,$Resource) {
    $json = gh api "repos/$Repository/$Resource"
    if ($LASTEXITCODE) { throw "Cannot query $Resource." }
    return $json | ConvertFrom-Json
}
$run = Invoke-VerificationRead { Read-ActionResource $Repository "actions/runs/$RunId" }
if (!$run -or $run.id -ne $RunId -or $run.status -ne 'completed' -or $run.conclusion -ne 'success' -or
    ($ExpectedSha -and $run.head_sha -cne $ExpectedSha)) { throw "Unsuccessful or mismatched run $RunId." }
Assert-BatchRun $run $Repository $run.head_sha $run.head_branch
$attempt=$run.run_attempt
$submitted = Join-Path $folder 'publication-submitted.json'
$legacy = Join-Path $folder 'publication-complete.json'
if (!(Test-Path $submitted) -and !(Test-Path $legacy)) {
    Invoke-VerificationRead {
        $incoming = Join-Path $folder "receipt-$([guid]::NewGuid())"
        gh run download $RunId --repo $Repository --name "publication-receipt-$attempt" --dir $incoming
        if ($LASTEXITCODE) { throw "Cannot download submission receipt for $RunId." }
        foreach ($name in 'publication-before.json','publication-registry.json','publication-submitted.json','publication-complete.json') {
            if (Test-Path -LiteralPath "$incoming/$name") {
                [IO.File]::Move("$incoming/$name", "$folder/$name", $true)
            }
        }
    }
}
if (!(Test-Path $submitted)) {
    # Preserve the old hosted receipt before writing any local verification results.
    if (!(Test-Path $legacy)) { throw 'Missing submission receipt.' }
    Copy-Item -LiteralPath $legacy -Destination $submitted
}
$receipt = Get-Content $submitted -Raw | ConvertFrom-Json -AsHashtable
if ($receipt.Contains('schemaVersion') -and $receipt.schemaVersion -ne 2) { throw 'Unknown submission format.' }
if ($receipt.batch -ne $RunId -or $receipt.repository -ne $Repository -or $receipt.sha -cne $run.head_sha -or
    $receipt.branch -cne $run.head_branch -or $receipt.build.sha -cne $receipt.sha -or
    $receipt.build.branch -cne $receipt.branch -or $receipt.build.status -ne 'Success' -or
    !$receipt.packages.Count -or ($receipt['attempt'] -and $receipt.attempt -ne $attempt)) { throw 'Submission receipt mismatch.' }
$buildPath="actions/runs/$($receipt.build.id)/attempts/$($receipt.build.attempt)"
$build=Invoke-VerificationRead { Read-ActionResource $Repository $buildPath }
$jobs=@(Invoke-VerificationRead { Get-ActionPages "repos/$Repository/$buildPath/jobs?per_page=100" jobs })
$build | Add-Member -NotePropertyName jobs -NotePropertyValue $jobs -Force
if ((Get-BuildDecision $receipt.sha $receipt.branch @($build)).status -ne 'Success') { throw 'Unqualified Build receipt.' }

$tags = @($receipt.packages.Keys)
if ($ExpectedTags -and ($tags -join ',') -cne ($ExpectedTags -join ',')) { throw 'Unexpected selection.' }
$source = Invoke-VerificationRead {
    $raw = gh api "repos/$Repository/contents/scripts/release/packages.json?ref=$($receipt.sha)" -H 'Accept: application/vnd.github.raw+json'
    if ($LASTEXITCODE) { throw 'Cannot query release manifest.' }
    ($raw -join [Environment]::NewLine) | ConvertFrom-Json
}
$selection = @(foreach ($p in $source.packages) {
    $tag="$($p.version)-$($p.packageId)"
    if ($tag -cnotin $tags) { continue }
    $parsed=ConvertFrom-MusoqPluginReleaseTag $tag
    $record=$receipt.packages[$tag]
    if ($receipt['schemaVersion'] -eq 2 -and $p.publishToNuGet -and
        ($record.package -notin 'Existing','Accepted' -or $record.symbols -notin 'Existing','Accepted')) {
        throw "Unconfirmed submission for $tag."
    }
    if (!$parsed -or $record.status -notin 'Published','Verified' -or
        ($record.action -ne 'Unchanged' -and $record.target -cne $receipt.sha) -or
        ($record.nuget -eq 'Disabled') -ne (!$p.publishToNuGet)) { throw "Invalid submission for $tag." }
    [pscustomobject]@{tag=$tag;version=$p.version;packageId=$p.packageId;channel=$parsed.Channel
        isPrerelease=$parsed.IsPrerelease;publishToNuGet=$p.publishToNuGet}
})
if (!$selection.Count -or ($selection.tag -join ',') -cne ($tags -join ',')) { throw 'Manifest selection mismatch.' }
$original=Join-Path $folder 'original'
if (!(Test-Path "$original/release-batch.json")) {
    Invoke-VerificationRead {
        $incoming = Join-Path $folder "bundle-$([guid]::NewGuid())"
        gh run download $RunId --repo $Repository --name "datasource-batch-$attempt" --dir $incoming
        if ($LASTEXITCODE) { throw 'Cannot download original artifacts. Restore the saved bundle to resume verification.' }
        if (Test-Path $original) { throw "Incomplete bundle in $original. Preserve it and restore the original files." }
        [IO.Directory]::Move($incoming, $original)
    }
}
if ($receipt['schemaVersion'] -eq 2 -and (!$receipt['bundleSHA256'] -or !$receipt['priorRegistrySHA256'])) {
    throw 'Missing submission evidence.'
}
$digest=$receipt['bundleSHA256']
if (!$digest) { $digest=Get-ReleaseDigest "$original/release-batch.json" }
$bundle=Read-ReleaseBundle $original $selection $receipt.sha $digest
foreach ($item in $bundle.items) {
    if (!$item.manifestSha256 -and $receipt.packages[$item.tag].action -in 'Publish','Resume') {
        throw "Missing original artifacts for $($item.tag)."
    }
}
$snapshot=Join-Path $folder 'publication-registry.json'
if (!(Test-Path $snapshot)) {
    Invoke-VerificationRead {
        gh release download plugin-registry --pattern plugin-registry.json --output $snapshot --repo $Repository --clobber
        if ($LASTEXITCODE) { throw 'Cannot download registry.' }
    }
}
if ((Get-ReleaseDigest $snapshot) -cne $receipt.registrySHA256) { throw 'Published registry digest mismatch.' }
$registry=Get-Content $snapshot -Raw | ConvertFrom-Json -AsHashtable
if ($receipt['schemaVersion'] -eq 2) {
    $live = Join-Path $folder 'registry-current.json'
    Invoke-VerificationRead {
        gh release download plugin-registry --pattern plugin-registry.json --output $live --repo $Repository --clobber
        if ($LASTEXITCODE) { throw 'Cannot download live registry.' }
    }
    $current=Get-Content $live -Raw | ConvertFrom-Json -AsHashtable
    Assert-RegistryHistory $registry $current
    $registry=$current
}
$before=Join-Path $folder 'publication-before.json'
if ($receipt['priorRegistrySHA256'] -and (Get-ReleaseDigest $before) -cne $receipt.priorRegistrySHA256) {
    throw 'Prior registry digest mismatch.'
}
if (Test-Path $before) {
    Assert-RegistryHistory (Get-Content $before -Raw | ConvertFrom-Json -AsHashtable) (Get-Content $snapshot -Raw | ConvertFrom-Json -AsHashtable)
    $receipt.priorVersionsPreserved=$true
}
Write-Host "Actions finished. Verifying $RunId locally."
Confirm-ReleasePackages $selection $receipt $bundle $registry $folder $Workers $TimeoutSeconds $PollSeconds
Write-Host "Verified receipt in $folder"
