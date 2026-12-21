# Internal writer. The batch coordinator validates all releases before calling this script.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$Repository,
    [Parameter(Mandatory)] [object]$Release,
    [Parameter(Mandatory)] [string]$TargetCommitish,
    [Parameter(Mandatory)] [hashtable]$Remote,
    [Parameter(Mandatory)] [ValidateSet('package','symbols','GitHub')] [string]$Phase,
    [string]$ArtifactDirectory
)

. "$PSScriptRoot/Release.Common.ps1"
$tag = $Release.tag
if ($TargetCommitish -cne (Get-CandidateSha) -or $Remote.tag -cne $tag -or
    ($Remote.target -and $Remote.target -cne $TargetCommitish)) {
    throw "Candidate mismatch for $tag."
}

$names = @(Get-ReleaseAssetPaths $Release)
$null = Read-ReleaseManifest $ArtifactDirectory $Release $TargetCommitish
$paths = @($names | ForEach-Object {Join-Path $ArtifactDirectory $_})
if ($Phase -ne 'GitHub') {
    if (!$Release.publishToNuGet) { throw 'NuGet disabled.' }
    $nugetFile = if ($Phase -eq 'package') { $paths[0] } else { $paths[1] }
    $key = $env:TRUSTED_NUGET_API_KEY
    if (!$key) { $key = $env:NUGET_MUSOQ_KEY }
    Invoke-ReleaseNuGetPublication -PublishToNuGet $true -PackageFiles @($nugetFile) -NuGetApiKey $key `
        -NuGetSource 'https://api.nuget.org/v3/index.json' -PackageId $Release.packageId -Version $Release.version
    return
}

if ($Remote.exists) {
    $missing = @($paths | Where-Object { !$Remote.assets.ContainsKey((Split-Path $_ -Leaf)) })
    if ($missing.Count) {
        gh release upload $tag @missing --repo $Repository
        if ($LASTEXITCODE) { throw "Cannot complete existing release $tag." }
    }
} else {
    $create = @('release','create',$tag,'--title',"Release $($Release.version) ($($Release.packageId))",
        '--generate-notes','--repo',$Repository,'--target',$TargetCommitish)
    if ($Release.isPrerelease) { $create += '--prerelease' }
    gh @create @paths
    if ($LASTEXITCODE) { throw "Cannot create release $tag." }
}
