[CmdletBinding()]
param([Parameter(Mandatory)] [string]$Directory)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/Publication.ps1"
$manifest = Get-Content "$Directory/release-artifacts.json" -Raw | ConvertFrom-Json
$fixture = @{folder=$Directory;manifest=$manifest;badPayload=$false}
$assets = foreach ($record in $manifest.files) {
    @{name=Split-Path $record.path -Leaf;size=$record.sizeBytes;digest="sha256:$($record.sha256)";state='uploaded'}
}
$fixture.assets = @($assets)
function Get-RepositoryResource($Repository,$Resource) {
    if ($Resource.StartsWith('git/ref/')) { return @{object=@{type='commit';sha=$fixture.manifest.commit}} }
    if ($Resource.StartsWith('releases/tags/')) {
        return @{tag_name=$fixture.manifest.tag; prerelease=$fixture.manifest.isPrerelease;draft=$false;created_at="2026-01-01T00:00:00Z";assets=$fixture.assets}
    }
    throw "Unexpected resource $Resource."
}
function gh {
    if ($args[0] -ne 'release' -or $args[1] -ne 'download') { throw "Unexpected gh $args" }
    $name = $args[[array]::IndexOf($args,'--pattern')+1]
    $file = $fixture.manifest.files | Where-Object { (Split-Path $_.path -Leaf) -ceq $name }
    $output = $args[[array]::IndexOf($args,'--output')+1]
    Copy-Item (Join-Path $fixture.folder $file.path) $output -Force
    $global:LASTEXITCODE=0
}
function Invoke-RestMethod($Uri,$OutFile,[switch]$SkipHttpErrorCheck,$StatusCodeVariable,$TimeoutSec) {
    if ($OutFile) {
        Set-Variable -Name $StatusCodeVariable -Value 200 -Scope 1
        Copy-Item (Join-Path $fixture.folder $fixture.manifest.files[0].path) $OutFile -Force
        $zip = [IO.Compression.ZipFile]::Open($OutFile,'Update')
        try {
            $null = $zip.CreateEntry('.signature.p7s')
            if ($fixture.badPayload) { $null = $zip.CreateEntry('unexpected.dll') }
        }
        finally { $zip.Dispose() }
        return
    }
    Set-Variable -Name $StatusCodeVariable -Value 200 -Scope 1
    return @{versions=@($fixture.manifest.version)}
}
$temp = Join-Path ([IO.Path]::GetTempPath()) "release-assets-$([guid]::NewGuid())"
try {
    $hosted = Read-GitHubRelease 'example/repo' $manifest $temp $Directory -MetadataOnly
    if (!$hosted.complete -or (Get-ChildItem -LiteralPath $hosted.directory -File)) { throw 'Hosted verification downloaded assets.' }
    $remote = Read-GitHubRelease 'example/repo' $manifest $temp $Directory
    if (!$remote.complete -or $remote.assets.Count -ne 7 -or $remote.target -cne $manifest.commit) { throw 'Remote verification failed.' }
    if ($manifest.publishToNuGet) {
        if ((Get-NuGetState $manifest $remote.directory $remote.expected) -ne 'Verified') { throw 'Expected verified feed.' }
        $fixture.badPayload=$true
        try { $null=Get-NuGetState $manifest $remote.directory $remote.expected; throw 'Accepted different package.' }
        catch { if ($_ -notmatch 'NuGet payload conflict') { throw } }
    }
    $fixture.assets[0].size++
    try { $null=Read-GitHubRelease 'example/repo' $manifest $temp $Directory -MetadataOnly; throw 'Accepted incorrect size.' }
    catch { if ($_ -notmatch 'Asset verification failed') { throw } }
    $fixture.assets[0].size--
    $fixture.assets[0].digest='sha256:incorrect'
    try { $null=Read-GitHubRelease 'example/repo' $manifest $temp $Directory; throw 'Accepted corrupt digest.' }
    catch { if ($_ -notmatch 'Asset verification failed') { throw } }
    Write-Host "Asset verification fixtures passed for $($manifest.tag)."
}
finally { if (Test-Path $temp) { Remove-Item -LiteralPath $temp -Recurse -Force } }
