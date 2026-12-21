$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/Publication.ps1"
function Expect-Blocked($Check, $Pattern) {
    try { & $Check } catch { if ($_ -match $Pattern) { return }; throw }
    throw "Expected publication to stop for $Pattern."
}
function Get-RepositoryResource($Repository,$Resource) {
    if ($Resource -like 'git/ref/*') { return @{object=@{type='tag';sha='tag-object'}} }
    if ($Resource -eq 'git/tags/tag-object') { return @{object=@{type='commit';sha='a'*40}} }
    throw "Unexpected GitHub request $Resource."
}
function gh { throw "Unexpected GitHub operation $args." }
$sha = 'a' * 40
if ((Get-TagCommit repo test) -cne $sha) { throw 'Annotated tag failed.' }
$old = @{tag='old';target='b'*40;complete=$true;exists=$true;nuget='Verified'}
if ((Resolve-PublicationState $old $sha $true $true $false) -ne 'Unchanged') { throw 'Existing All member was not preserved.' }
Expect-Blocked {Resolve-PublicationState $old $sha $false $true $false} 'Conflicting tag'
$old.target=$sha
Expect-Blocked {Resolve-PublicationState $old $sha $true $false $false} 'already exists'
$old.nuget='Missing'
if ((Resolve-PublicationState $old $sha $true $true $false) -ne 'Existing') { throw 'Unexpected NuGet resubmission.' }
$old.complete=$false
Expect-Blocked {Resolve-PublicationState $old $sha $true $true $false} 'original artifacts'
if ((Resolve-PublicationState $old $sha $true $true $true) -ne 'Resume') { throw 'Expected asset repair.' }
$old.exists=$false
$old.nuget='Verified'
Expect-Blocked {Resolve-PublicationState $old $sha $true $true $false} 'original artifacts'
$old.nuget='Indexing'
Expect-Blocked {Resolve-PublicationState $old $sha $true $true $true} 'indexing pending'

$work = Join-Path ([IO.Path]::GetTempPath()) "release-recovery-$([guid]::NewGuid())"
function Assert-ReleaseTip($Repository,$Branch,$Sha) {
    if ($store.moved) { throw 'Branch moved during preflight.' }
}
$store = @{rejectSymbols=$false;expected=16;pushed=@{};moved=$true;writes=0;registry=0;fail=$true;releases=@{};indexing=0}
function Read-RemoteRelease($Repository, $Release, $Directory, $Original) {
    $done = $store.releases.ContainsKey($Release.tag)
    $state = if (!$Release.publishToNuGet) { 'Disabled' } elseif (!$done) { 'Missing' }
        elseif ($store.indexing -gt 0) { $store.indexing--; 'Indexing' } else { 'Verified' }
    return @{target=$sha;tag=$Release.tag;exists=$done;complete=$done;nuget=$state;assets=@{}}
}
function Read-GitHubRelease($Repository, $Release, $Directory, $Original) {
    return @{target=$sha; complete=$store.releases.ContainsKey($Release.tag); assets=@{}}
}
function Invoke-VerifiedWrite($Context,$Item,$Phase) {
    if ($Phase -ne 'GitHub') {
        if ($Phase -eq 'symbols' -and $store.rejectSymbols) { throw '403 (Forbidden)' }
        $key = "$($Item.release.tag)/$Phase"
        if ($store.pushed.ContainsKey($key)) { throw "Duplicate submission $key." }
        $store.pushed[$key]=$true
        return
    }
    if ($store.pushed.Count -ne (2*$store.expected)) { throw 'GitHub upload before all submissions.' }
    if ($store.writes -eq 10 -and $store.fail) { throw 'Simulated interruption' }
    if ($store.releases.ContainsKey($Item.release.tag)) { throw 'Duplicate publication.' }
    $store.writes++
    $store.releases[$Item.release.tag]=$true
}
function Update-BatchRegistry($Context,$Plan) {
    if ($Plan.Count -ne 17 -or @($Plan | Where-Object { !$_.remote.complete }).Count) { throw 'Incomplete reconciliation.' }
    '{}' | Set-Content (Join-Path $Context.work 'publication-before.json')
    $store.registry++
    return 'fixture'
}
try {
    New-Item -ItemType Directory $work | Out-Null
    $selection = @(1..17 | ForEach-Object { @{tag="1.0.0-Musoq.DataSources.P$_";publishToNuGet=($_ -ne 17)} })
    $context = @{sha=$sha;branch='release/17.2.1';repository='example/repo';run=20;build=@{id=18};
        selection=$selection;all=$true;skip=$true;resume='';directory=$work;work=$work}
    $bundle = @{items=@($selection | ForEach-Object { @{tag=$_.tag;manifestSha256='digest'} })}
    Expect-Blocked {Invoke-PublicationBatch $context $bundle} 'Branch moved'
    $store.moved=$false
    $bundle.items[-1].manifestSha256=$null
    Expect-Blocked {Invoke-PublicationBatch $context $bundle} 'Missing qualified artifacts'
    if ($store.writes -or $store.registry) { throw 'Preflight allowed a partial write.' }
    $bundle.items[-1].manifestSha256='digest'
    Expect-Blocked {Invoke-PublicationBatch $context $bundle} 'Simulated interruption'
    $partial = Get-Content "$work/publication-partial.json" -Raw | ConvertFrom-Json -AsHashtable
    if ($store.writes -ne 10 -or $store.registry -or $partial.packages.Values.Where({$_.status -eq 'Published'}).Count -ne 10) {
        throw 'Partial state not recorded.'
    }
    $store.fail=$false
    $context.previous=$partial
    $context.resume='20'
    $context.run=21
    Invoke-PublicationBatch $context $bundle
    $result = Get-Content "$work/publication-submitted.json" -Raw | ConvertFrom-Json -AsHashtable
    if ($store.writes -ne 17 -or $store.registry -ne 1 -or $result.packages.Count -ne 17 -or
        $result.packages[$selection[-1].tag].nuget -ne 'Disabled') { throw 'Resume failed.' }
    $store.expected=17
    $store.pushed.Clear()
    $store.releases.Clear()
    $store.writes=0
    $store.registry=0
    $context.previous=$null
    $context.resume=''
    $selection[-1].publishToNuGet=$true
    function Start-Sleep { throw 'Hosted wait' }
    function Get-NuGetState { throw 'Unexpected availability check after submission' }
    Invoke-PublicationBatch $context $bundle
    if ($store.writes -ne 17 -or $store.registry -ne 1) { throw 'Full submission failed.' }
    if ($store.pushed.Count -ne 34) { throw 'Missing NuGet uploads.' }
    $store.pushed.Clear()
    $store.releases.Clear()
    $store.writes=0
    $store.registry=0
    $store.rejectSymbols=$true
    Expect-Blocked {Invoke-PublicationBatch $context $bundle} 'Forbidden'
    $partial = Get-Content "$work/publication-partial.json" -Raw | ConvertFrom-Json -AsHashtable
    $first=$partial.packages[$selection[0].tag]
    if ($first.package -ne 'Accepted' -or $first.symbols -ne 'Rejected' -or $store.writes) {
        throw 'Package and symbol evidence was not persisted independently.'
    }
    $context.previous=$partial
    $context.resume='21'
    $first.symbols='Uncertain'
    Expect-Blocked {Get-PublicationPlan $context $bundle} 'Uncertain symbols'
    $first.symbols='Rejected'
    $store.rejectSymbols=$false
    Invoke-PublicationBatch $context $bundle
    if ($store.pushed.Count -ne 34 -or $store.registry -ne 1) { throw 'Symbol recovery failed.' }
    if ($result.packages[$selection[0].tag].nuget -ne 'Indexing') { throw 'Must defer feed verification.' }
}
finally {
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
}
Write-Host 'Publication recovery tests passed.'
