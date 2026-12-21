# Internal writer. The batch coordinator validates all releases before calling this script.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$Repository,
    [Parameter(Mandatory)] [object]$Release,
    [Parameter(Mandatory)] [string]$TargetCommitish,
    [Parameter(Mandatory)] [hashtable]$Remote,
    [Parameter(Mandatory)] [ValidateSet('Publish','Resume','RestoreNuGet')] [string]$Action,
    [string]$ArtifactDirectory
)

. "$PSScriptRoot/Release.Common.ps1"
$tag = $Release.tag
if ($TargetCommitish -cne (Get-CandidateSha) -or $Remote.tag -cne $tag -or
    ($Remote.target -and $Remote.target -cne $TargetCommitish)) {
    throw "Candidate mismatch for $tag."
}

$names = @(Get-ReleaseAssetPaths $Release)
if ($Action -eq 'RestoreNuGet') {
    if (!$Remote.complete) { throw 'Restoration requires a complete immutable release.' }
    $nugetFiles = @($names[0..1] | ForEach-Object {Join-Path $Remote.directory (Split-Path $_ -Leaf)})
} else {
    $null = Read-ReleaseManifest $ArtifactDirectory $Release $TargetCommitish
    $paths = @($names | ForEach-Object {Join-Path $ArtifactDirectory $_})
    $nugetFiles = $paths[0..1]
}

if ($Release.publishToNuGet) {
    $key = $env:TRUSTED_NUGET_API_KEY
    if (!$key) { $key = $env:NUGET_MUSOQ_KEY }
    if ($Remote.nuget -eq 'Verified') {
        # The primary upload may have succeeded before the separate symbol push.
        $nugetFiles = @($nugetFiles[1])
    }
    Invoke-ReleaseNuGetPublication -PublishToNuGet $true -PackageFiles $nugetFiles -NuGetApiKey $key `
        -NuGetSource 'https://api.nuget.org/v3/index.json' -PackageId $Release.packageId -Version $Release.version
} else { Write-Host "Skipping NuGet for registry-only package $tag." }

if ($Action -eq 'RestoreNuGet') { return }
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
