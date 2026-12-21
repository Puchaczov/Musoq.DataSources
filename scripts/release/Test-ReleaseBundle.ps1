$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/Release.Bundle.ps1"
function Expect-Failure([scriptblock]$Operation) {
    try { & $Operation } catch { return }
    throw "Accepted an invalid bundle in $Operation"
}
$root = Join-Path ([IO.Path]::GetTempPath()) "release-bundle-$([guid]::NewGuid())"
$release = @{packageId='Musoq.DataSources.Sample'; tag='1.0.0-Musoq.DataSources.Sample'
    version='1.0.0'; publishToNuGet=$false}
$sha = 'a' * 40
try {
    $directory = Join-Path $root $release.tag
    foreach ($path in (Get-ReleaseAssetPaths $release)) {
        $full = Join-Path $directory $path
        New-Item -ItemType Directory -Force (Split-Path $full) | Out-Null
        Set-Content -LiteralPath $full $path
    }
    $manifest = $release.Clone()
    $manifest.commit = $sha
    $manifest.files = @(Get-AssetRecords $directory $release)
    $file = Join-Path $directory 'release-artifacts.json'
    $manifest | ConvertTo-Json -Depth 6 | Set-Content $file
    $digest = Write-ReleaseBundle $root @($release) @($release.tag) $sha
    $null = Read-ReleaseBundle $root @($release) $sha $digest
    Expect-Failure { Read-ReleaseBundle $root @($release) ('b'*40) $digest }
    Expect-Failure { Read-ReleaseBundle $root @($release) $sha ('0'*64) }
    foreach ($property in 'packageId','version','commit','tag','publishToNuGet') {
        $copy = $manifest.Clone()
        $copy[$property]='wrong'
        $copy | ConvertTo-Json -Depth 6 | Set-Content $file
        Expect-Failure { Read-ReleaseManifest $directory $release $sha }
    }
    $path = $manifest.files[0].path
    foreach ($bad in '../outside', '/tmp/package', 'C:\package', 'plugins/incorrect.zip') {
        $manifest.files[0].path = $bad
        $manifest | ConvertTo-Json -Depth 6 | Set-Content $file
        Expect-Failure { Read-ReleaseManifest $directory $release $sha }
    }
    $manifest.files[0].path = $path
    $manifest | ConvertTo-Json -Depth 6 | Set-Content $file
    Set-Content (Join-Path $directory $path) ('a' * $path.Length)
    Expect-Failure { Read-ReleaseBundle $root @($release) $sha $digest }
    Remove-Item -LiteralPath (Join-Path $directory $path)
    Expect-Failure { Read-ReleaseManifest $directory $release $sha }
}
finally {
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}
Write-Host 'Bundle tests passed.'
