. "$PSScriptRoot/Release.Common.ps1"
. "$PSScriptRoot/../common/Plugin-ArtifactIntegrity.ps1"

function Get-RepositoryResource($Repository, $Resource) {
    if (!$env:GITHUB_API_URL) {
        $json = gh api "repos/$Repository/$Resource"
        if ($LASTEXITCODE) { throw "Cannot query $Resource." }
        return $json | ConvertFrom-Json
    }
    $headers = @{Accept='application/vnd.github+json'}
    if ($env:GH_TOKEN) { $headers.Authorization = "Bearer $env:GH_TOKEN" }
    $response = Invoke-RestMethod -Uri "$env:GITHUB_API_URL/repos/$Repository/$Resource" -Headers $headers `
        -SkipHttpErrorCheck -StatusCodeVariable code -TimeoutSec 60
    if ($code -eq 404) { return }
    if ($code -ne 200) { throw "GitHub returned $code reading $Resource." }
    return $response
}

function Get-TagCommit($Repository, $Tag) {
    $ref = Get-RepositoryResource $Repository "git/ref/tags/$Tag"
    if (!$ref) { return }
    $target = $ref.object
    for ($i=0; $target.type -eq 'tag' -and $i -lt 8; $i++) {
        $target = (Get-RepositoryResource $Repository "git/tags/$($target.sha)").object
    }
    if ($target.type -ne 'commit' -or $target.sha -cnotmatch '^[0-9a-f]{40}$') { throw "Invalid target for $Tag." }
    return $target.sha
}

function Get-PackagePayload($Path, $Release) {
    $archive = [IO.Compression.ZipFile]::OpenRead($Path)
    try {
        $spec = @($archive.Entries | Where-Object FullName -Match '^[^/]+\.nuspec$')
        if ($spec.Count -ne 1) { throw "Expected a single nuspec in $Path." }
        $reader = [IO.StreamReader]::new($spec[0].Open())
        try { $identity = ([xml]$reader.ReadToEnd()).package.metadata } finally { $reader.Dispose() }
        if ($identity.id -cne $Release.packageId -or $identity.version -ne $Release.version) {
            throw "NuGet identity mismatch for $($Release.tag)."
        }
        # The repository signature can be added by NuGet after upload.
        $entries = [Collections.Generic.SortedDictionary[string,string]]::new([StringComparer]::Ordinal)
        foreach ($entry in $archive.Entries) {
            if ($entry.FullName -ceq '.signature.p7s') { continue }
            $stream = $entry.Open()
            try { $entries.Add($entry.FullName, [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream))) }
            finally { $stream.Dispose() }
        }
        return ($entries | ConvertTo-Json -Compress)
    }
    finally { $archive.Dispose() }
}

function Get-NuGetState($Release, $Directory, $ExpectedPackage, [switch]$IndexedOnly) {
    if (!$Release.publishToNuGet) { return 'Disabled' }
    $id = $Release.packageId.ToLowerInvariant()
    $v = $Release.version.ToLowerInvariant()
    $base = "https://api.nuget.org/v3-flatcontainer/$id"
    $index = Invoke-RestMethod "$base/index.json" -SkipHttpErrorCheck -StatusCodeVariable status -TimeoutSec 60
    if ($status -notin 200,404) { throw "Cannot inspect NuGet index for $id ($status)." }
    $indexed = $status -eq 200 -and $index.versions -contains $v
    if ($IndexedOnly -and !$indexed) { return 'Indexing' }
    $path = Join-Path $Directory 'nuget.payload'
    Invoke-RestMethod "$base/$v/$id.$v.nupkg" -OutFile $path -SkipHttpErrorCheck -StatusCodeVariable status -TimeoutSec 90
    if ($status -eq 404) {
        if ($indexed) { return 'Indexing' }
        return 'Missing'
    }
    if ($status -ne 200) { throw "Cannot verify NuGet download for $id ($status)." }
    if (!$ExpectedPackage -or !(Test-Path -LiteralPath $ExpectedPackage)) {
        throw "NuGet already contains $id $v. Resume with the original qualified assets."
    }
    if ((Get-PackagePayload $path $Release) -cne (Get-PackagePayload $ExpectedPackage $Release)) {
        throw "NuGet payload conflict for $($Release.tag)."
    }
    if (!$indexed) { return 'Indexing' }
    return 'Verified'
}

function Resolve-PublicationState($Remote, $Sha, [bool]$All, [bool]$SkipExisting, [bool]$Resume) {
    if ($Remote.target -and $Remote.target -cne $Sha) {
        if ($All -and $SkipExisting -and $Remote.complete) {
            return 'Unchanged'
        }
        throw "Conflicting tag $($Remote.tag) at $($Remote.target)."
    }
    if ($Remote.nuget -eq 'Indexing') { throw "NuGet indexing pending for $($Remote.tag)." }
    if ($Remote.complete) {
        if (!$SkipExisting) { throw "Release $($Remote.tag) already exists." }
        return 'Existing'
    }
    if ($Remote.exists -or $Remote.nuget -eq 'Verified') {
        if (!$Resume) { throw "Partial release $($Remote.tag) requires original artifacts and resume_run_id." }
        return 'Resume'
    }
    return 'Publish'
}

function Read-GitHubRelease($Repository, $Release, $Work, $Original, [switch]$MetadataOnly) {
    $tag = $Release.tag
    $directory = Join-Path $Work $tag
    New-Item -ItemType Directory -Force $directory | Out-Null
    $target = Get-TagCommit $Repository $tag
    $github = Get-RepositoryResource $Repository "releases/tags/$tag"
    $names = @(Get-ReleaseAssetPaths $Release | ForEach-Object { Split-Path $_ -Leaf })
    $paths = @{}
    foreach ($relative in Get-ReleaseAssetPaths $Release) { $paths[(Split-Path $relative -Leaf)] = $relative }
    $files = @{}
    $metadata = $null
    if ($github) {
        if (!$target -or $github.tag_name -cne $tag -or $github.draft -or $github.prerelease -ne $Release.isPrerelease) {
            throw "Conflicting GitHub release $tag."
        }
        foreach ($asset in $github.assets) {
            if ($asset.digest -cnotmatch '^sha256:[0-9a-f]{64}$' -or $names -cnotcontains $asset.name -or $files.ContainsKey($asset.name) -or $asset.state -ne 'uploaded') {
                throw "Asset verification failed for $tag. Unexpected, duplicate or invalid asset."
            }
            $path = Join-Path $directory $asset.name
            if ($MetadataOnly -and $Original) {
                $path = Join-Path $Original $paths[$asset.name]
            } elseif ($MetadataOnly -and $asset.name -cne 'plugin-release-metadata.json') {
                if ($asset.size -le 0 -or $asset.digest -cnotmatch '^sha256:[0-9a-f]{64}$') {
                    throw "Missing asset integrity for $tag $($asset.name)."
                }
                $files[$asset.name] = $asset.digest.Substring(7)
                continue
            } elseif (!(Test-Path -LiteralPath $path) -or (Get-ReleaseDigest $path) -cne $asset.digest.Substring(7)) {
                gh release download $tag --repo $Repository --pattern $asset.name --output $path --clobber
                if ($LASTEXITCODE) { throw "Cannot download $path." }
            }
            $hash = Get-ReleaseDigest $path
            if ((Get-Item $path).Length -ne $asset.size -or $asset.digest -cne "sha256:$hash") {
                throw "Asset verification failed for $path."
            }
            $files[$asset.name] = $hash
        }
        if ($files.Count -eq $names.Count) {
            $source = if ($MetadataOnly -and $Original) { $Original } else { $directory }
            $metadata = Read-MusoqPluginReleaseMetadata (Join-Path $source 'plugin-release-metadata.json')
            if ($metadata.releaseTag -cne $tag) { throw "Wrong metadata for $tag." }
            foreach ($rid in $script:MusoqRequiredArtifactPlatforms) {
                $record = $metadata.artifacts.$rid
                if ($MetadataOnly) {
                    $asset = $github.assets | Where-Object name -CEQ $record.fileName
                    if ($asset.size -ne $record.sizeBytes -or $files[$record.fileName] -cne $record.sha256) {
                        throw "ZIP metadata conflict for $tag $rid."
                    }
                } else { Assert-MusoqArtifactMatchesRecord (Join-Path $directory $record.fileName) $record | Out-Null }
            }
            if (!$MetadataOnly) {
                $null = Get-PackagePayload (Join-Path $directory $names[0]) $Release
                $null = Get-PackagePayload (Join-Path $directory $names[1]) $Release
            }
        }
    }
    if ($Original) {
        $expected = Join-Path $Original "nupkgs/$($names[0])"
        foreach ($relative in Get-ReleaseAssetPaths $Release) {
            $name = Split-Path $relative -Leaf
            if ($files.ContainsKey($name) -and $files[$name] -cne (Get-ReleaseDigest (Join-Path $Original $relative))) {
                throw "Immutable asset conflict for $tag $name."
            }
        }
    } else { $expected = Join-Path $directory $names[0] }
    return @{tag=$tag; target=$target; exists=[bool]$github; complete=[bool]$metadata; assets=$files
        metadata=$metadata; directory=$directory; expected=$expected
        createdAt=if ($github) { $github.created_at } }
}

function Read-RemoteRelease($Repository, $Release, $Work, $Original, $Prior) {
    $remote = Read-GitHubRelease $Repository $Release $Work $Original -MetadataOnly
    # A missing download is never evidence that an existing release needs a new upload.
    $remote.nuget = if (!$Release.publishToNuGet) { 'Disabled' }
        elseif ($remote.complete) { 'Existing' }
        elseif ($Prior -and $Prior.package -eq 'Accepted') { 'Accepted' }
        else { Get-NuGetState $Release $remote.directory $remote.expected }
    return $remote
}

function Assert-RegisteredRelease($Registry, $Release, $Remote) {
    $id = $Release.packageId
    $entry = $Registry.versionHistory[$id][$Release.version]
    if ($Registry.plugins.name -cnotcontains $id -or $entry.releaseTag -cne $Release.tag -or
        $entry.channel -cne $Release.channel -or $entry.isPrerelease -ne $Release.isPrerelease -or
        !(Test-MusoqCompatibilityEqual $entry.runtimeCompatibility $Remote.metadata.runtimeCompatibility)) {
        throw "Registry mismatch for $($Release.tag)."
    }
    foreach ($rid in $script:MusoqRequiredArtifactPlatforms) {
        foreach ($key in 'fileName','sizeBytes','md5','sha256') {
            if ($entry.artifacts[$rid][$key] -cne $Remote.metadata.artifacts.$rid.$key) {
                throw "Registry mismatch for $($Release.tag) $rid $key."
            }
        }
    }
}

function Get-PublicationPlan($Context, $Bundle) {
    $actions = foreach ($release in $Context.selection) {
        $tag = $release.tag
        $original = $null
        if ($Bundle -and @($Bundle.items | Where-Object { $_.tag -ceq $tag -and $_.manifestSha256 }).Count) {
            $original = Join-Path $Context.directory $tag
        }
        $prior = if ($Context['previous']) { $Context.previous.packages[$tag] }
        $remote = Read-RemoteRelease $Context.repository $release $Context.work $original $prior
        $action = Resolve-PublicationState $remote $Context.sha $Context.all $Context.skip ($Context.resume -and $original)
        if ($Bundle -and $action -in 'Resume','Publish' -and !$original) {
            throw "Missing qualified artifacts for $tag. Publication state changed."
        }
        $uploads = @{}
        foreach ($kind in 'package','symbols') {
            $state = if (!$release.publishToNuGet) { 'Disabled' }
                elseif ($remote.complete) { 'Existing' }
                elseif ($kind -eq 'package' -and $remote.nuget -eq 'Verified') { 'Accepted' }
                elseif ($prior) { $prior[$kind] }
                else { 'Pending' }
            if ($state -eq 'Rejected') { $state = 'Pending' }
            if ($state -notin 'Pending','Existing','Accepted','Disabled' -or
                (!$remote.complete -and $release.publishToNuGet -and $state -in 'Existing','Disabled')) {
                throw "Uncertain $kind submission for $tag. Reconcile before recovery."
            }
            $uploads[$kind] = $state
        }
        Write-Host "$tag $action"
        [pscustomobject]@{release=$release; action=$action; remote=$remote; original=$original; uploads=$uploads}
    }
    return $actions
}

function Update-BatchRegistry($Context, $Plan) {
    $verified = @{}
    $published = foreach ($item in $Plan) {
        $verified[$item.release.tag] = $item.remote
        $r = $item.release
        @{ Name=$r.packageId; ShortName=(Get-ShortName $r.packageId); Version=$r.version
           ReleaseTag=$r.tag; ReleaseDate=[datetime]::UtcNow; Artifacts=(Get-ArtifactNames $r.packageId) }
    }
    & "$PSScriptRoot/../Update-PluginRegistry.ps1" -Repository $Context.repository -PublishedPlugins @($published) `
        -VerifiedReleases $verified -PriorSnapshotPath (Join-Path $Context.work 'publication-before.json')
    $snapshot = Join-Path $Context.work 'publication-registry.json'
    gh release download plugin-registry --pattern plugin-registry.json --output $snapshot --repo $Context.repository --clobber
    if ($LASTEXITCODE) { throw 'Cannot verify published registry.' }
    $registry = Get-Content -Raw -LiteralPath $snapshot | ConvertFrom-Json -AsHashtable
    foreach ($item in $Plan) { Assert-RegisteredRelease $registry $item.release $item.remote }
    return Get-ReleaseDigest $snapshot
}

function Invoke-VerifiedWrite($Context, $Item, $Phase) {
    & "$PSScriptRoot/Publish-Release.ps1" -Repository $Context.repository -Release $Item.release `
        -TargetCommitish $Context.sha -Remote $Item.remote -Phase $Phase -ArtifactDirectory $Item.original
}

function Invoke-PublicationBatch($Context, $Bundle) {
    $record = $null
    $partial = Join-Path $Context.work 'publication-partial.json'
    $receipt = [ordered]@{
        repository=$Context.repository; branch=$Context.branch; sha=$Context.sha; build=$Context.build
        schemaVersion=2; attempt=$env:GITHUB_RUN_ATTEMPT; bundleSHA256=$Context['digest']
        batch=$Context.run; resumedFrom=$Context.resume; packages=[ordered]@{}
    }
    try {
        # Preflight the complete selection inside the registry lock, before any write.
        $plan = @(Get-PublicationPlan $Context $Bundle)
        # Recheck the branch after all remote preflight requests.
        Assert-ReleaseTip $Context.repository $Context.branch $Context.sha
        foreach ($item in $plan) {
            $receipt.packages[$item.release.tag] = @{
                action=$item.action;status='Pending';package=$item.uploads.package;symbols=$item.uploads.symbols
            }
        }
        Save-ReleaseJson $partial $receipt
        foreach ($item in $plan) {
            $record = $receipt.packages[$item.release.tag]
            foreach ($kind in 'package','symbols') {
                if ($record[$kind] -ne 'Pending') { continue }
                $record.status = 'Publishing'
                # An interrupted process must never leave a sent request recorded as pending.
                $record[$kind] = 'Uncertain'
                Save-ReleaseJson $partial $receipt
                try { Invoke-VerifiedWrite $Context $item $kind }
                catch {
                    if ($_.Exception.Message -match 'NuGet API key is required|NuGet push could not start|\b(401|403) \((Unauthorized|Forbidden)\)') {
                        $record[$kind] = 'Rejected'
                    }
                    throw
                }
                $record[$kind] = 'Accepted'
                Save-ReleaseJson $partial $receipt
            }
        }
        foreach ($item in $plan) {
            $release = $item.release
            $record = $receipt.packages[$release.tag]
            if ($item.action -in 'Publish','Resume') {
                $record.status = 'Publishing'
                Save-ReleaseJson $partial $receipt
                Invoke-VerifiedWrite $Context $item GitHub
                $item.remote = Read-GitHubRelease $Context.repository $release $Context.work $item.original -MetadataOnly
                if (!$item.remote.complete -or $item.remote.target -cne $Context.sha) { throw "Incorrect tag target for $($release.tag)." }
            }
            $record.target = $item.remote.target
            $record.nuget = if ($release.publishToNuGet) { 'Indexing' } else { 'Disabled' }
            $record.assets = $item.remote.assets
            $record.status = 'Published'
            Save-ReleaseJson $partial $receipt
        }
        $record = $null
        $receipt.registrySHA256 = Update-BatchRegistry $Context $plan
        $receipt.priorRegistrySHA256 = Get-ReleaseDigest (Join-Path $Context.work 'publication-before.json')
        $receipt.submittedAtUtc = [datetime]::UtcNow.ToString('o')
        Save-ReleaseJson (Join-Path $Context.work 'publication-submitted.json') $receipt
        Remove-Item -LiteralPath $partial
    }
    catch {
        if ($record) { $record.status = 'Failed' }
        $receipt.failed = $true
        Save-ReleaseJson $partial $receipt
        throw
    }
}
