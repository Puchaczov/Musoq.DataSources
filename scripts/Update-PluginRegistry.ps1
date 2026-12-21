param(
    [Parameter(Mandatory=$true)]
    [string]$Repository,
    [string]$PublishedMetadataPath = "",
    [array]$PublishedPlugins = @(),
    [switch]$RegenerateFromReleases,
    [hashtable]$VerifiedReleases = @{},
    [string]$PriorSnapshotPath,
    [string]$RemovedTag
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Off
if ($RemovedTag -and !$RegenerateFromReleases) { throw 'Removal requires rollback regeneration.' }
$descriptions = @{}

. "$PSScriptRoot/common/Plugin-Config.ps1"
. "$PSScriptRoot/common/RegistryPolicy.ps1"
. "$PSScriptRoot/common/Plugin-ArtifactIntegrity.ps1"

function ConvertTo-Iso8601String {
    param([object]$Value)

    if ($null -eq $Value) {
        return $null
    }

    if ($Value -is [DateTime]) {
        return $Value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", [System.Globalization.CultureInfo]::InvariantCulture)
    }

    $dateTime = [DateTime]::Parse($Value, [System.Globalization.CultureInfo]::InvariantCulture)
    return $dateTime.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", [System.Globalization.CultureInfo]::InvariantCulture)
}

function Get-Field {
    param(
        [Parameter(Mandatory=$true)]
        [object]$Object,
        [Parameter(Mandatory=$true)]
        [string]$Name
    )

    if ($Object -is [System.Collections.IDictionary]) {
        return $Object[$Name]
    }

    return $Object.$Name
}

function Set-RegistryVersionHistory {
    param(
        [Parameter(Mandatory=$true)]
        [hashtable]$Registry,
        [Parameter(Mandatory=$true)]
        [string]$PluginName,
        [Parameter(Mandatory=$true)]
        [string]$Version,
        [Parameter(Mandatory=$true)]
        [string]$ReleaseTag,
        [Parameter(Mandatory=$true)]
        [string]$ReleaseDate,
        [object]$RuntimeCompatibility = $null,
        [object]$ArtifactIntegrity = $null
    )

    if (-not $Registry.versionHistory.ContainsKey($PluginName)) {
        $Registry.versionHistory[$PluginName] = @{}
    }

    $entry = New-MusoqVersionHistoryEntry `
        -ReleaseTag $ReleaseTag `
        -ReleaseDate $ReleaseDate `
        -Version $Version `
        -RuntimeCompatibility $RuntimeCompatibility `
        -Artifacts $ArtifactIntegrity

    $Registry.versionHistory[$PluginName][$Version] = $entry
}

function Test-ValidPluginData {
    param([object]$Plugin)

    $errors = @()
    $name = Get-Field -Object $Plugin -Name "Name"
    $version = Get-Field -Object $Plugin -Name "Version"
    $shortName = Get-Field -Object $Plugin -Name "ShortName"
    $releaseTag = Get-Field -Object $Plugin -Name "ReleaseTag"
    $releaseDate = Get-Field -Object $Plugin -Name "ReleaseDate"
    $description = Get-Field -Object $Plugin -Name "Description"
    $tags = Get-Field -Object $Plugin -Name "Tags"
    $artifacts = Get-Field -Object $Plugin -Name "Artifacts"
    $runtimeCompatibility = Get-Field -Object $Plugin -Name "RuntimeCompatibility"
    $artifactIntegrity = Get-Field -Object $Plugin -Name "ArtifactIntegrity"

    if (-not $name) {
        $errors += "Missing Name"
    } elseif (-not (Test-ValidPluginName -Name $name)) {
        $errors += "Invalid Name format: $name"
    }

    if (-not $version) {
        $errors += "Missing Version"
    } elseif (-not (Test-ValidVersion -Version $version)) {
        $errors += "Invalid Version format: $version"
    }

    if (-not $shortName) {
        $errors += "Missing ShortName"
    } elseif (-not (Test-ValidShortName -ShortName $shortName)) {
        $errors += "Invalid ShortName format: $shortName"
    }

    if (-not $releaseTag) {
        $errors += "Missing ReleaseTag"
    } else {
        $parsedTag = ConvertFrom-MusoqPluginReleaseTag -ReleaseTag $releaseTag
        if (-not $parsedTag -or $parsedTag.Version -ne $version -or $parsedTag.PluginName -ne $name) {
            $errors += "Invalid ReleaseTag format"
        }
    }

    if (-not $releaseDate) {
        $errors += "Missing ReleaseDate"
    } else {
        try {
            $releaseDateStr = ConvertTo-Iso8601String -Value $releaseDate
            if ($releaseDateStr -notmatch '^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$') {
                $errors += "Invalid ReleaseDate format (expected ISO 8601)"
            }
        }
        catch {
            $errors += "Invalid ReleaseDate format (expected ISO 8601)"
        }
    }

    if ($description -and -not (Test-ValidDescription -Description $description)) {
        $errors += "Invalid Description"
    }

    if ($tags -and -not (Test-ValidTags -Tags $tags)) {
        $errors += "Invalid Tags"
    }

    if ($artifacts) {
        foreach ($key in $artifacts.Keys) {
            if ($key -notmatch '^(windows|linux|macos|alpine)-(x64|arm64)$') {
                $errors += "Invalid artifact platform key: $key"
            }

            $artifactName = $artifacts[$key]
            if ($artifactName -notmatch '^Musoq\.DataSources\.[A-Za-z0-9]+-(windows|linux|macos|alpine)-(x64|arm64)\.zip$') {
                $errors += "Invalid artifact name: $artifactName"
            }
        }
    }

    if (($null -eq $runtimeCompatibility) -xor ($null -eq $artifactIntegrity)) {
        $errors += "RuntimeCompatibility and ArtifactIntegrity must be supplied together"
    }
    elseif ($null -ne $runtimeCompatibility) {
        try {
            Assert-MusoqPluginCompatibility -Compatibility $runtimeCompatibility
            foreach ($platform in $script:MusoqRequiredArtifactPlatforms) {
                $record = Get-Field -Object $artifactIntegrity -Name $platform
                if ($null -eq $record) {
                    throw "Missing required artifact integrity platform '$platform'."
                }

                $fileName = [string](Get-Field -Object $record -Name "fileName")
                $expectedFileName = "$name-$platform.zip"
                if ($fileName -ne $expectedFileName) {
                    throw "Invalid artifact filename '$fileName' for '$platform'. Expected '$expectedFileName'."
                }
                Assert-MusoqArtifactRecord -Record $record -Context "$name $version $platform"
            }
        }
        catch {
            $errors += "Invalid runtime compatibility or artifact integrity metadata: $_"
        }
    }

    return @{
        IsValid = ($errors.Count -eq 0)
        Errors = $errors
    }
}

function Get-PluginDataFromRelease {
    param(
        [string]$ReleaseTag,
        [string]$Repository
    )

    $parsedTag = ConvertFrom-MusoqPluginReleaseTag -ReleaseTag $ReleaseTag
    if (-not $parsedTag) {
        return $null
    }

    $pluginName = $parsedTag.PluginName
    $version = $parsedTag.Version

    # Batch publication already checked these release assets against GitHub.
    $verified = $VerifiedReleases[$ReleaseTag]
    if ($verified) {
        if (!$verified.complete -or $verified.tag -cne $ReleaseTag -or !$verified.createdAt) {
            throw "Incomplete release evidence for $ReleaseTag."
        }
        $releaseInfo = $verified
    } else {
        $releaseInfoJson = gh release view $ReleaseTag --repo $Repository --json createdAt,assets 2>$null
        if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($releaseInfoJson)) { return $null }
        $releaseInfo = $releaseInfoJson | ConvertFrom-Json
    }
    $releaseDate = if ($releaseInfo.createdAt) {
        ConvertTo-Iso8601String -Value $releaseInfo.createdAt
    } else {
        (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", [System.Globalization.CultureInfo]::InvariantCulture)
    }

    $pluginData = @{
        Name = $pluginName
        ShortName = Get-ShortName $pluginName
        Version = $version
        ReleaseTag = $ReleaseTag
        ReleaseDate = $releaseDate
        Artifacts = Get-ArtifactNames -ProjectName $pluginName
    }

    if ($verified) {
        $releaseMetadata = $verified.metadata
        Assert-MusoqPluginReleaseMetadata $releaseMetadata
    } else {
        $releaseMetadataAssets = @($releaseInfo.assets | Where-Object { $_.name -eq $script:MusoqPluginReleaseMetadataFileName })
        if ($releaseMetadataAssets.Count -eq 0) {
            return $pluginData
        }
        if ($releaseMetadataAssets.Count -ne 1) {
            throw "Duplicate metadata on $ReleaseTag."
        }

        $metadataDirectory = Join-Path ([System.IO.Path]::GetTempPath()) "plugin-release-metadata-$([guid]::NewGuid().ToString('N'))"
        try {
            New-Item -ItemType Directory -Path $metadataDirectory -Force | Out-Null
            gh release download $ReleaseTag `
                --repo $Repository `
                --pattern $script:MusoqPluginReleaseMetadataFileName `
                --dir $metadataDirectory 2>$null
            if ($LASTEXITCODE -ne 0) {
                throw "Could not download metadata for $ReleaseTag."
            }
            $releaseMetadata = Read-MusoqPluginReleaseMetadata -Path (Join-Path $metadataDirectory $script:MusoqPluginReleaseMetadataFileName)
        }
        finally {
            if (Test-Path -LiteralPath $metadataDirectory) {
                Remove-Item -LiteralPath $metadataDirectory -Recurse -Force -ErrorAction SilentlyContinue
            }
        }
    }
    if ($releaseMetadata.plugin -ne $pluginName -or
        $releaseMetadata.version -ne $version -or
        $releaseMetadata.releaseTag -ne $ReleaseTag) {
        throw "Metadata identity differs for $ReleaseTag."
    }
    $catalog = Get-ReleaseCatalogFields $releaseMetadata
    if ($catalog -and !$descriptions.ContainsKey($ReleaseTag)) { $descriptions[$ReleaseTag] = $catalog }
    $pluginData.RuntimeCompatibility = $releaseMetadata.runtimeCompatibility
    $pluginData.ArtifactIntegrity = $releaseMetadata.artifacts
    return $pluginData
}

function New-EmptyRegistry {
    param([string]$Repository)

    return @{
        schemaVersion = "1.2"
        lastUpdated = ""
        repository = "https://github.com/$Repository"
        plugins = @()
        versionHistory = @{}
    }
}

function Test-RegistryStructure {
    param([hashtable]$Registry)

    if (-not $Registry.ContainsKey('schemaVersion')) { return $false }
    if (-not $Registry.ContainsKey('plugins')) { return $false }
    if ($Registry.schemaVersion -and -not ($Registry.schemaVersion -match '^\d+\.\d+$')) { return $false }
    if ($Registry.repository -and -not ($Registry.repository -match '^https://github\.com/[a-zA-Z0-9\-_]+/[a-zA-Z0-9\.\-_]+$')) { return $false }

    return $true
}

function Repair-VersionHistory {
    param([hashtable]$Registry)

    if (-not $Registry.versionHistory -or $Registry.versionHistory -isnot [hashtable]) {
        $Registry.versionHistory = @{}
        return
    }

    $cleanVersionHistory = @{}
    foreach ($pluginName in @($Registry.versionHistory.Keys)) {
        if (-not (Test-ValidPluginName -Name $pluginName)) {
            Write-Warning "Removing invalid version history for plugin '$pluginName'"
            continue
        }

        $versionEntries = $Registry.versionHistory[$pluginName]
        if ($versionEntries -isnot [hashtable]) {
            continue
        }

        $cleanVersions = @{}
        foreach ($version in @($versionEntries.Keys)) {
            if (-not (Test-ValidVersion -Version $version)) {
                Write-Warning "Removing invalid version '$version' from history for '$pluginName'"
                continue
            }

            $entry = $versionEntries[$version]
            $releaseTag = Get-Field -Object $entry -Name "releaseTag"
            $releaseDate = Get-Field -Object $entry -Name "releaseDate"
            $parsedTag = ConvertFrom-MusoqPluginReleaseTag -ReleaseTag $releaseTag
            if (-not $parsedTag -or $parsedTag.Version -ne $version -or $parsedTag.PluginName -ne $pluginName) {
                Write-Warning "Removing version '$version' from history for '$pluginName' because releaseTag is invalid"
                continue
            }

            try {
                $releaseDate = ConvertTo-Iso8601String -Value $releaseDate
            }
            catch {
                Write-Warning "Removing version '$version' from history for '$pluginName' because releaseDate is invalid"
                continue
            }

            $cleanEntry = New-MusoqVersionHistoryEntry `
                -ReleaseTag $releaseTag `
                -ReleaseDate $releaseDate `
                -Version $version `
                -RuntimeCompatibility (Get-Field -Object $entry -Name "runtimeCompatibility") `
                -Artifacts (Get-Field -Object $entry -Name "artifacts")

            $cleanVersions[$version] = $cleanEntry
        }

        if ($cleanVersions.Count -gt 0) {
            $cleanVersionHistory[$pluginName] = $cleanVersions
        }
    }

    $Registry.versionHistory = $cleanVersionHistory
}

function New-RegistryPluginEntry {
    param(
        [Parameter(Mandatory=$true)]
        [string]$PluginName,
        [Parameter(Mandatory=$true)]
        [hashtable]$VersionEntries
    )

    $projection = Get-MusoqPluginRegistryProjection -Versions $VersionEntries
    if (-not $projection) {
        return $null
    }

    $latestVersion = $projection.LatestVersion
    $latestInfo = $VersionEntries[$latestVersion]
    $tag = $latestInfo.releaseTag
    $metadata = $descriptions[$tag]
    if (!$metadata) {
        # Legacy assets predate embedded catalog fields. Read data only, never execute a tagged project.
        $project = Join-Path $tempDir "$PluginName.csproj"
        $xml = gh api "repos/$Repository/contents/$PluginName/$PluginName.csproj?ref=$tag" -H "Accept: application/vnd.github.raw+json"
        if ($LASTEXITCODE -or !$xml) { throw "Cannot resolve legacy catalog fields for $tag." }
        $xml | Set-Content -LiteralPath $project
        $metadata = Get-ProjectMetadata -Project (Get-Item -LiteralPath $project)
    }

    return @{
        name = $PluginName
        shortName = $metadata.shortName
        description = $metadata.description
        tags = @($metadata.tags)
        latestVersion = $latestVersion
        releaseTag = $latestInfo.releaseTag
        releaseDate = $latestInfo.releaseDate
        latestStableVersion = $projection.LatestStableVersion
        latestPrereleaseVersion = $projection.LatestPrereleaseVersion
        channels = $projection.Channels
        artifacts = Get-ArtifactNames -ProjectName $PluginName
    }
}

function Assert-CatalogPreserved {
    param($Before, $After, $Policy, $RollbackTag)
    foreach ($plugin in $Before.plugins) {
        if ($Policy[$plugin.name].withdrawn -or ($RollbackTag -and $plugin.releaseTag -ceq $RollbackTag)) { continue }
        if ($After.plugins.name -cnotcontains $plugin.name) { throw "Lost plugin $($plugin.name)." }
    }
    foreach ($name in $Before.versionHistory.Keys) {
        if ($Policy[$name].withdrawn) { continue }
        foreach ($version in $Before.versionHistory[$name].Keys) {
            $old = $Before.versionHistory[$name][$version]
            if ($RollbackTag -and $old.releaseTag -ceq $RollbackTag) { continue }
            if (!$After.versionHistory[$name]) { throw "Lost history for $name." }
            $new = $After.versionHistory[$name][$version]
            if (!$new -or $new.releaseTag -cne $old.releaseTag) { throw "Lost history for $name $version." }
            if ($old.runtimeCompatibility -and (!$new.runtimeCompatibility -or
                !(Test-MusoqCompatibilityEqual -Left $old.runtimeCompatibility -Right $new.runtimeCompatibility))) {
                throw "Changed compatibility for $name $version."
            }
            if ($old.artifacts) {
                foreach ($rid in $script:MusoqRequiredArtifactPlatforms) {
                    foreach ($key in 'fileName','sizeBytes','md5','sha256') {
                        if (!$new.artifacts -or $old.artifacts[$rid][$key] -cne $new.artifacts.$rid.$key) {
                            throw "Changed artifact $rid for $name $version."
                        }
                    }
                }
            }
        }
    }
}

function Rebuild-RegistryPlugins {
    param([hashtable]$Registry, [hashtable]$Policy, $Before, [array]$SelectedNames)

    Set-MusoqRegistryPolicy -Registry $Registry -Policy $Policy

    $plugins = @()
    foreach ($pluginName in @($Registry.versionHistory.Keys | Sort-Object)) {
        # A legacy registry may retain versions of retired plugins outside the installable catalog.
        if ($Before.versionHistory.ContainsKey($pluginName) -and $Before.plugins.name -notcontains $pluginName -and
            $SelectedNames -notcontains $pluginName) { continue }
        $entry = New-RegistryPluginEntry -PluginName $pluginName -VersionEntries $Registry.versionHistory[$pluginName]
        if ($entry) {
            $entry.experimental = [bool]$Policy[$pluginName].experimental
            $plugins += $entry
        }
    }

    $Registry.plugins = $plugins
}

if (-not (Test-ValidRepository -Repository $Repository)) {
    Write-Error "Invalid repository format: $Repository. Expected 'owner/repo' format."
    exit 1
}

if ($PublishedMetadataPath) {
    if ($PublishedMetadataPath -match '\.\.[/\\]') {
        Write-Error "Invalid metadata path: path traversal not allowed"
        exit 1
    }

    if (Test-Path $PublishedMetadataPath) {
        try {
            $rawContent = Get-Content $PublishedMetadataPath -Raw
            if ($rawContent.Length -gt 10MB) {
                Write-Error "Metadata file too large (max 10MB)"
                exit 1
            }

            $PublishedPlugins = @($rawContent | ConvertFrom-Json -AsHashtable)
        }
        catch {
            Write-Error "Failed to parse metadata file: $_"
            exit 1
        }
    }
}

$validatedPlugins = @()
foreach ($plugin in $PublishedPlugins) {
    $validation = Test-ValidPluginData -Plugin $plugin
    if ($validation.IsValid) {
        $validatedPlugins += $plugin
    } else {
        throw "Invalid plugin data for '$(Get-Field -Object $plugin -Name "Name")': $($validation.Errors -join ', ')"
    }
}
$PublishedPlugins = $validatedPlugins

$hasNewPlugins = $PublishedPlugins.Count -gt 0
if ($hasNewPlugins) {
    Write-Host "Updating plugin registry with $($PublishedPlugins.Count) new plugin(s)..." -ForegroundColor Cyan
} else {
    Write-Host "No new plugins to add. Checking if registry needs to be created or updated..." -ForegroundColor Cyan
}

$registryTag = $script:RegistryReleaseTag
$registryFile = $script:RegistryFileName
$tempDir = Join-Path ([System.IO.Path]::GetTempPath()) "plugin-registry-$(Get-Random)"

try {
    New-Item -ItemType Directory -Path $tempDir -Force | Out-Null
    $localRegistryPath = Join-Path $tempDir $registryFile

    $registryReleaseExists = $false
    $lookup = gh api "repos/$Repository/releases/tags/$registryTag" --include 2>&1
    if ($LASTEXITCODE -eq 0) { $registryReleaseExists = $true }
    elseif (($lookup -join ' ') -notmatch 'HTTP/\S+ 404\b') { throw 'Cannot determine registry existence.' }

    $registry = $null
    if ($registryReleaseExists) {
        Write-Host "  Downloading existing registry..." -ForegroundColor Gray
        Push-Location $tempDir
        try {
            gh release download $registryTag --pattern $registryFile --repo $Repository
            if ($LASTEXITCODE -or (Get-Item $localRegistryPath).Length -gt 50MB) { throw 'Cannot load registry safely.' }
        }
        finally { Pop-Location }
        $raw = Get-Content -LiteralPath $localRegistryPath -Raw
        $registry = $raw | ConvertFrom-Json -AsHashtable
        if (!(Test-RegistryStructure $registry) -or $registry.versionHistory -isnot [hashtable]) {
            throw 'Invalid registry. Refusing to replace existing catalog.'
        }
        $previousCatalog = $raw | ConvertFrom-Json -AsHashtable
        foreach ($plugin in $previousCatalog.plugins) { $descriptions[$plugin.releaseTag] = $plugin }
    } else {
        $registry = New-EmptyRegistry -Repository $Repository
        $previousCatalog = New-EmptyRegistry -Repository $Repository
    }

    if ($PriorSnapshotPath) {
        $previousCatalog | ConvertTo-Json -Depth 30 | Set-Content -LiteralPath $PriorSnapshotPath
    }
    $registry.schemaVersion = "1.2"
    $registry.repository = "https://github.com/$Repository"
    Repair-VersionHistory -Registry $registry
    $policy = Get-MusoqRegistryPolicy -Repository $Repository
    foreach ($previous in $registry.withdrawals) {
        if (!$policy[$previous.name].withdrawn) {
            # Withdrawn history is intentionally absent from the cached catalog.
            $RegenerateFromReleases = $true
            break
        }
    }

    if (-not $hasNewPlugins -and -not $RegenerateFromReleases) {
        Write-Host "No new plugins provided. Will scan existing releases to ensure registry is up-to-date..." -ForegroundColor Cyan
        $RegenerateFromReleases = $true
    }

    if ($RegenerateFromReleases -or -not $registryReleaseExists -or $registry.versionHistory.Count -eq 0) {
        Write-Host "  Scanning existing releases to populate registry..." -ForegroundColor Cyan
        if ($RegenerateFromReleases) {
            $registry.versionHistory = @{}
        }

        $tags = gh api --paginate "repos/$Repository/releases?per_page=100" --jq '.[] | select(.draft == false) | .tag_name'
        if ($LASTEXITCODE -ne 0) { throw "Cannot enumerate release history for $Repository." }
        if ($tags) {
            foreach ($tag in $tags) {
                if ($tag -eq $registryTag -or !(ConvertFrom-MusoqPluginReleaseTag $tag)) {
                    continue
                }

                $pluginFromRelease = Get-PluginDataFromRelease -ReleaseTag $tag -Repository $Repository
                if (!$pluginFromRelease) { throw "Cannot read $tag." }

                $validation = Test-ValidPluginData -Plugin $pluginFromRelease
                if (-not $validation.IsValid) {
                    Write-Warning "Skipping invalid release '$tag': $($validation.Errors -join ', ')"
                    continue
                }

                Set-RegistryVersionHistory `
                    -Registry $registry `
                    -PluginName $pluginFromRelease.Name `
                    -Version $pluginFromRelease.Version `
                    -ReleaseTag $pluginFromRelease.ReleaseTag `
                    -ReleaseDate $pluginFromRelease.ReleaseDate `
                    -RuntimeCompatibility $pluginFromRelease.RuntimeCompatibility `
                    -ArtifactIntegrity $pluginFromRelease.ArtifactIntegrity

                Write-Host "    Found release: $tag" -ForegroundColor Gray
            }
        }
    }

    foreach ($plugin in $PublishedPlugins) {
        $releaseTag = Get-Field -Object $plugin -Name "ReleaseTag"
        $pluginFromRelease = Get-PluginDataFromRelease -ReleaseTag $releaseTag -Repository $Repository
        if (-not $pluginFromRelease) {
            throw "Cannot read selected release $releaseTag."
        }
        $validation = Test-ValidPluginData -Plugin $pluginFromRelease
        if (!$validation.IsValid) { throw "Invalid release $releaseTag." }

        $pluginName = $pluginFromRelease.Name
        $version = $pluginFromRelease.Version
        $releaseDate = $pluginFromRelease.ReleaseDate

        Write-Host "  Adding $pluginName v$version to registry..." -ForegroundColor Gray

        Set-RegistryVersionHistory `
            -Registry $registry `
            -PluginName $pluginName `
            -Version $version `
            -ReleaseTag $pluginFromRelease.ReleaseTag `
            -ReleaseDate $releaseDate `
            -RuntimeCompatibility $pluginFromRelease.RuntimeCompatibility `
            -ArtifactIntegrity $pluginFromRelease.ArtifactIntegrity
    }

    $selectedNames = @($PublishedPlugins | ForEach-Object { Get-Field $_ 'Name' })
    Rebuild-RegistryPlugins -Registry $registry -Policy $policy -Before $previousCatalog -SelectedNames $selectedNames
    Assert-CatalogPreserved $previousCatalog $registry $policy $RemovedTag
    $registry.lastUpdated = (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", [System.Globalization.CultureInfo]::InvariantCulture)

    if ($registry.plugins.Count -gt 1000) {
        Write-Error "Registry contains too many plugins ($($registry.plugins.Count)). Maximum allowed: 1000"
        exit 1
    }

    $registryJson = $registry | ConvertTo-Json -Depth 20
    $registryBytes = [System.Text.Encoding]::UTF8.GetByteCount($registryJson)
    if ($registryBytes -gt 50MB) {
        Write-Error "Registry file too large: $([math]::Round($registryBytes / 1MB, 2)) MB. Maximum allowed: 50 MB"
        exit 1
    }

    Assert-RegistryTagArrays -RegistryJson $registryJson

    $registryJson | Set-Content -Path $localRegistryPath -Encoding UTF8
    Write-Host "  Registry updated with $($registry.plugins.Count) total plugin(s) ($([math]::Round($registryBytes / 1KB, 2)) KB)" -ForegroundColor Gray

    if ($registryReleaseExists) {
        gh release upload $registryTag $localRegistryPath --clobber --repo $Repository
        if ($LASTEXITCODE -ne 0) {
            Write-Error "Failed to upload registry to existing release"
            exit 1
        }
        Write-Host "  Updated registry in release '$registryTag'" -ForegroundColor Green
    } else {
        gh release create $registryTag --title "Plugin Registry" --notes "Auto-updated plugin registry for Musoq plugin discovery." $localRegistryPath --repo $Repository
        if ($LASTEXITCODE -ne 0) {
            Write-Error "Failed to create registry release"
            exit 1
        }
        Write-Host "  Created registry release '$registryTag'" -ForegroundColor Green
    }

    Write-Host "Plugin registry update complete!" -ForegroundColor Cyan
}
finally {
    if (Test-Path $tempDir) {
        Remove-Item $tempDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
