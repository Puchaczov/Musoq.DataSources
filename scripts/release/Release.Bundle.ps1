function Save-ReleaseJson($Path, $Value) {
    $Value | ConvertTo-Json -Depth 30 | Set-Content -LiteralPath "$Path.tmp" -Encoding utf8
    [IO.File]::Move("$Path.tmp", $Path, $true)
}

function Get-CandidateSha {
    $sha = git -C "$PSScriptRoot/../.." rev-parse HEAD
    if ($LASTEXITCODE -or $sha -cnotmatch '^[a-f0-9]{40}$') { throw 'Cannot determine candidate commit.' }
    return $sha
}

function Get-ReleaseAssetPaths($Release) {
    $stem = "$($Release.packageId).$($Release.version)"
    "nupkgs/$stem.nupkg"
    "nupkgs/$stem.snupkg"
    foreach ($rid in 'windows-x64','linux-x64','macos-arm64','alpine-x64') {
        "plugins/$($Release.packageId)-$rid.zip"
    }
    'plugin-release-metadata.json'
}

function Get-ReleaseDigest($File) {
    (Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Get-AssetRecords($Directory, $Release) {
    foreach ($path in (Get-ReleaseAssetPaths $Release)) {
        $file = Get-Item -LiteralPath (Join-Path $Directory $path) -ErrorAction Stop
        if ($file.PSIsContainer -or $file.LinkType -or $file.Directory.LinkType -or !$file.Length) {
            throw "Invalid release file $path."
        }
        [ordered]@{path=$path; sizeBytes=$file.Length; sha256=Get-ReleaseDigest $file.FullName}
    }
}

function Read-ReleaseManifest($Directory, $Release, $Sha) {
    $file = Join-Path $Directory 'release-artifacts.json'
    $manifest = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
    if ($Sha -cnotmatch '^[a-f0-9]{40}$' -or $manifest.commit -cne $Sha -or
        $manifest.tag -cne $Release.tag -or $manifest.packageId -cne $Release.packageId -or
        $manifest.version -cne $Release.version -or $manifest.publishToNuGet -isnot [bool] -or
        $manifest.publishToNuGet -ne $Release.publishToNuGet) {
        throw "Release manifest identity mismatch for $($Release.tag)."
    }
    # Derive the allowlist independently. Never open a path supplied by a downloaded manifest.
    $actual = @(Get-AssetRecords $Directory $Release)
    if ($manifest.files.Count -ne $actual.Count) { throw 'Wrong asset count.' }
    for ($i=0; $i -lt $actual.Count; $i++) {
        $record = $manifest.files[$i]
        $expected = $actual[$i]
        if ($record.path -cne $expected.path -or $record.sizeBytes -ne $expected.sizeBytes -or
            $record.sha256 -cne $expected.sha256) { throw "Asset mismatch at $($expected.path)." }
    }
    return $manifest
}

function Write-ReleaseBundle($Directory, $Selection, $PackedTags, $Sha) {
    $items = foreach ($release in $Selection) {
        $digest = $null
        if ($PackedTags -ccontains $release.tag) {
            $folder = Join-Path $Directory $release.tag
            $null = Read-ReleaseManifest $folder $release $Sha
            $digest = Get-ReleaseDigest (Join-Path $folder 'release-artifacts.json')
        }
        [ordered]@{tag=$release.tag; publishToNuGet=$release.publishToNuGet; manifestSha256=$digest}
    }
    $path = Join-Path $Directory 'release-batch.json'
    [ordered]@{commit=$Sha; items=@($items)} | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $path
    Get-ReleaseDigest $path
}

function Read-ReleaseBundle($Directory, $Selection, $Sha, $Digest) {
    $path = Join-Path $Directory 'release-batch.json'
    if ((Get-ReleaseDigest $path) -cne $Digest) { throw 'Batch digest mismatch.' }
    $bundle = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    if ($bundle.commit -cne $Sha -or !$Selection.Count -or $bundle.items.Count -ne $Selection.Count) {
        throw 'Batch selection or commit mismatch.'
    }
    for ($i=0; $i -lt $Selection.Count; $i++) {
        $release = $Selection[$i]
        $item = $bundle.items[$i]
        if ($item.tag -cne $release.tag -or $item.publishToNuGet -isnot [bool] -or
            $item.publishToNuGet -ne $release.publishToNuGet) { throw 'Batch selection has changed.' }
        if ($null -eq $item.manifestSha256) { continue }
        $folder = Join-Path $Directory $release.tag
        if ((Get-ReleaseDigest (Join-Path $folder 'release-artifacts.json')) -cne $item.manifestSha256) {
            throw "Manifest changed for $($release.tag)."
        }
        $null = Read-ReleaseManifest $folder $release $Sha
    }
    return $bundle
}
