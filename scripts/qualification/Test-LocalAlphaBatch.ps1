#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $RegistrySnapshot,
    [Parameter(Mandatory)][string] $EvidenceDirectory
)

. "$PSScriptRoot/../release/Release.Common.ps1"
. "$PSScriptRoot/../common/Plugin-Versioning.ps1"

$root = Get-ReleaseRepositoryRoot
$sha = Get-CandidateSha
function Assert-UnchangedCheckout {
    $changes = git -C $root status --porcelain
    if ($LASTEXITCODE -or $changes -or (Get-CandidateSha) -cne $sha) {
        throw 'Use an unchanged, clean candidate checkout.'
    }
}
Assert-UnchangedCheckout
$history = (Get-Content -LiteralPath $RegistrySnapshot -Raw | ConvertFrom-Json -AsHashtable -Depth 100).versionHistory
$out = (New-Item -ItemType Directory -Path $EvidenceDirectory).FullName
$bundle = (New-Item -ItemType Directory -Path "$out/bundle").FullName
$plugins = (New-Item -ItemType Directory -Path "$out/plugins").FullName
$selection = & "$PSScriptRoot/../release/Resolve-BatchRelease.ps1" -Selection All -Json | ConvertFrom-Json
if ($selection.Count -ne 17 -or @($selection.tag | Sort-Object -Unique).Count -ne 17) {
    throw 'Expected all 17 registered datasources.'
}
$selection | ConvertTo-Json | Set-Content "$out/selection.json"
$stable = @{}
foreach ($item in $selection) {
    $id = $item.packageId
    $versions = $history[$id]
    if (!$versions -or $versions.Contains($item.version)) { throw "Missing baseline or version collision for $id" }
    $stable[$id] = (Get-MusoqPluginRegistryProjection $versions).LatestStableVersion
    $major = (ConvertTo-MusoqSemVer $stable[$id]).Major + 1
    if (!$item.publishToNuGet -or !$item.isPrerelease -or $item.channel -ne 'alpha' -or
        $item.version -cne "$major.0.0-alpha.2") { throw "Unexpected alpha version or channel for $id" }
}

$solution = Join-Path $root 'Musoq.DataSources.sln'
dotnet restore $solution -v:q *> "$out/restore.log"
if ($LASTEXITCODE) { throw "Restore failed. See $out/restore.log" }
dotnet build $solution -c Release --no-restore -v:q *> "$out/build.log"
if ($LASTEXITCODE) { throw "Build failed. See $out/build.log" }
$checks = foreach ($item in $selection) {
    $id = $item.packageId
    $tag = $item.tag
    $folder = Join-Path $bundle $tag
    Write-Host "Checking $tag"
    & "$PSScriptRoot/../release/Pack-Release.ps1" -Tag $tag -OutputPath $folder -NoRestore *> "$out/$id.log"
    & "$PSScriptRoot/../release/Test-ReleaseSmoke.ps1" -Tag $tag -ArtifactDirectory $folder *>> "$out/$id.log"
    $manifest = Read-ReleaseManifest $folder $item $sha
    if ($manifest.channel -ne 'alpha' -or !$manifest.isPrerelease) { throw "Wrong release channel for $id" }
    foreach ($name in 'Musoq.Schema','Musoq.Plugins') {
        $range = $manifest.runtimeCompatibility.hostPackages.$name
        if ($range.minimumVersionInclusive -ne '18.0.0-alpha.2' -or $range.maximumVersionExclusive -ne '19.0.0') {
            throw "Unexpected ABI for $id"
        }
    }

    # Project an addition in memory. Keep the downloaded registry unchanged.
    $versions = $history[$id]
    $versions[$item.version] = New-MusoqVersionHistoryEntry -ReleaseTag $tag -Version $item.version `
        -ReleaseDate ([DateTime]::UtcNow.ToString('o')) -RuntimeCompatibility $manifest.runtimeCompatibility `
        -Artifacts $manifest.pluginArtifactIntegrity
    $projection = Get-MusoqPluginRegistryProjection $versions
    if ($projection.LatestVersion -cne $stable[$id] -or $projection.Channels.stable.version -cne $stable[$id] -or
        $projection.Channels.alpha.releaseTag -cne $tag -or $projection.LatestPrereleaseVersion -cne $item.version) {
        throw "Unexpected registry projection for $id"
    }
    Copy-Item "$folder/plugins/*.zip" $plugins
    [ordered]@{package=$id; stable=$stable[$id]; alpha=$item.version; files=$manifest.files.Count}
}
$checks | ConvertTo-Json | Set-Content "$out/projections.json"
$digest = Write-ReleaseBundle $bundle $selection $selection.tag $sha
$verified = Read-ReleaseBundle $bundle $selection $sha $digest
if (@($verified.items | Where-Object manifestSha256).Count -ne 17 -or
    @(Get-ChildItem "$plugins/*.zip").Count -ne 68) { throw 'Incomplete release bundle.' }

$previous = $env:MUSOQ_PLUGIN_ARTIFACTS_DIR
try {
    $env:MUSOQ_PLUGIN_ARTIFACTS_DIR = $plugins
    dotnet test "$root/Musoq.DataSources.RepresentativeTests" -c Release --no-build `
        --filter FullyQualifiedName~PluginPackageSmokeTests --logger 'console;verbosity=minimal' *> "$out/plugins.log"
    if ($LASTEXITCODE) { throw "Plugin checks failed. See $out/plugins.log" }
} finally {
    $env:MUSOQ_PLUGIN_ARTIFACTS_DIR = $previous
}
& "$PSScriptRoot/Test-ReleasePackages.ps1" -PackageDirectory $bundle -EvidenceDirectory "$out/nuget"
Assert-UnchangedCheckout
Save-ReleaseJson "$out/qualification.json" ([ordered]@{
    status='passed-local'; commit=$sha; bundleSha256=$digest; registrySha256=Get-ReleaseDigest $RegistrySnapshot
    releases=$checks.Count; assets=($checks.files | Measure-Object -Sum).Sum
})
Write-Output "$out/qualification.json"
