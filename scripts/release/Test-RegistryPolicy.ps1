$ErrorActionPreference = 'Stop'
$fixture = Get-Content "$PSScriptRoot/fixtures/registry-lifecycle.json" -Raw
$state = @{
    catalog = $fixture
    policy = '{"Musoq.DataSources.Git":{"experimental":true},"Musoq.DataSources.Search":{"withdrawn":true}}'
    scans = 0
}

# Intercept every GitHub operation, including the final upload.
function gh {
    $global:LASTEXITCODE = 0
    $tag = $args[2]
    $parsed = if ($args[0] -eq 'release') { ConvertFrom-MusoqPluginReleaseTag $tag }
    $entry = if ($parsed -and $sample.versionHistory[$parsed.PluginName]) { $sample.versionHistory[$parsed.PluginName][$parsed.Version] }
    switch -Wildcard ("$($args[0]) $($args[1])") {
        'api repos/example/datasources/releases/tags/plugin-registry' { return '{}' }
        'api repos/example/datasources/contents/Musoq.DataSources.*' {
            return '<Project><PropertyGroup><Version>2.0.0</Version><Description>From tag</Description><PackageTags>search</PackageTags></PropertyGroup></Project>'
        }
        'api repos/example/datasources/contents/scripts/release/registry-policy.json' { return $state.policy }
        'api --paginate' {
            $state.scans++
            if ($state.onlyTags) { return $state.onlyTags }
            return @('1.0.0-Musoq.DataSources.Json', '1.1.0-Musoq.DataSources.Git',
                '1.2.0-beta.1-Musoq.DataSources.Os', '1.0.0-Musoq.DataSources.Search',
                '2.0.0-Musoq.DataSources.Search')
        }
        'release view' {
            if ($entry -and !$state.loseIntegrity) { return '{"createdAt":"2026-06-20T10:15:00Z","assets":[{"name":"plugin-release-metadata.json"}]}' }
            return '{"createdAt":"2026-06-20T10:15:00Z","assets":[]}'
        }
        'release download' {
            if ($entry) {
                $metadata = @{formatVersion=1;plugin=$parsed.PluginName;version=$parsed.Version;releaseTag=$tag
                    channel=$entry.channel;isPrerelease=$entry.isPrerelease;artifacts=$entry.artifacts
                    runtimeCompatibility=$entry.runtimeCompatibility}
                $metadata | ConvertTo-Json -Depth 15 | Set-Content (Join-Path $args[-1] 'plugin-release-metadata.json')
            } else { Set-Content -LiteralPath 'plugin-registry.json' -Value $state.catalog }
        }
        'release upload' { $state.catalog = Get-Content -LiteralPath $args[3] -Raw }
        default { throw "Unexpected GitHub invocation $args" }
    }
}

function Invoke-RegistryFixture {
    param([array]$Published, [switch]$Regenerate)
    & "$PSScriptRoot/../Update-PluginRegistry.ps1" -Repository example/datasources `
        -PublishedPlugins $Published -RegenerateFromReleases:$Regenerate
    return ($state.catalog | ConvertFrom-Json -AsHashtable)
}

function Assert-Withdrawn {
    param($Registry)
    if ($Registry.schemaVersion -ne '1.2' -or $Registry.plugins.Count -ne 3 -or
        $Registry.plugins.name -contains 'Musoq.DataSources.Search' -or
        $Registry.plugins.shortName -contains 'search' -or
        $Registry.versionHistory.Keys -contains 'Musoq.DataSources.Search' -or
        $Registry.withdrawals.Count -ne 1 -or $Registry.withdrawals[0].name -ne 'Musoq.DataSources.Search') {
        throw 'Withdrawal failed to remove public entries and history.'
    }
    $experimental = @($Registry.plugins | Where-Object { $_.experimental })
    if ($experimental.Count -ne 1 -or $experimental[0].name -ne 'Musoq.DataSources.Git' -or
        $experimental[0].channels.stable.version -ne '1.1.0' -or
        $Registry.versionHistory['Musoq.DataSources.Os']['1.2.0-beta.1'].channel -ne 'beta') {
        throw 'Experimental policy changed version eligibility.'
    }
}

$sample = $fixture | ConvertFrom-Json -AsHashtable
Assert-Withdrawn $sample
$state.policy = Get-Content "$PSScriptRoot/registry-policy.json" -Raw
. "$PSScriptRoot/../common/Plugin-Config.ps1"
. "$PSScriptRoot/../common/RegistryPolicy.ps1"
Get-MusoqRegistryPolicy -Repository example/datasources | Out-Null
$state.policy = '{"Musoq.DataSources.Git":{"experimental":true},"Musoq.DataSources.Search":{"withdrawn":true}}'
$search = @{
    Name = 'Musoq.DataSources.Search'
    ShortName = 'search'
    Version = '2.0.0'
    ReleaseTag = '2.0.0-Musoq.DataSources.Search'
    ReleaseDate = '2026-06-20T10:15:00Z'
    Artifacts = @{ 'linux-x64' = 'Musoq.DataSources.Search-linux-x64.zip' }
}
$git = $search.Clone()
$git.Name = 'Musoq.DataSources.Git'
$git.ShortName = 'git'
$git.Version = '1.1.0'
$git.ReleaseTag = '1.1.0-Musoq.DataSources.Git'
$git.Artifacts = @{ 'linux-x64' = 'Musoq.DataSources.Git-linux-x64.zip' }
Assert-Withdrawn (Invoke-RegistryFixture -Published @($search))
Assert-Withdrawn (Invoke-RegistryFixture -Published @($search, $git))
if ($state.scans) { throw 'Expected incremental updates.' }
Assert-Withdrawn (Invoke-RegistryFixture -Regenerate)
$state.policy = '{}'
$restored = Invoke-RegistryFixture -Published @($git)
if ($state.scans -ne 2 -or $restored.withdrawals.Count -ne 0 -or
    $restored.versionHistory['Musoq.DataSources.Search'].Count -ne 2 -or
    $restored.plugins.experimental -contains $true) {
    throw 'Reinstatement must restore eligible history and public defaults.'
}
$legacy = $restored
$legacy.Remove('withdrawals')
foreach ($plugin in $legacy.plugins) { $plugin.Remove('experimental') }
$state.catalog = $legacy | ConvertTo-Json -Depth 20
$updated = Invoke-RegistryFixture -Published @($git)
if ($updated.plugins.Count -ne 4 -or $state.scans -ne 2) { throw 'Legacy update lost history.' }

foreach ($policy in @('{"Search":{"withdrawn":true}}', '{"Musoq.DataSources.Search":{"withdrawn":"false"}}',
    '{"Musoq.DataSources.Search":{"withdraw":true}}', '[]')) {
    $state.policy = $policy
    $failed = $false
    try { Invoke-RegistryFixture -Published @($git) | Out-Null } catch { $failed = $true }
    if (!$failed) { throw 'Malformed policy was accepted.' }
}
$state.policy = '{}'
$state.loseIntegrity = $true
$before = $state.catalog
$failed = $false
try { Invoke-RegistryFixture -Published @($git) | Out-Null } catch { $failed = $_ -match 'Changed compatibility' }
if (!$failed -or $state.catalog -cne $before) { throw 'Integrity downgrade was accepted.' }
$state.loseIntegrity = $false

# A maintenance checkout lacks one of the catalog projects. No project lookup is allowed.
$catalog = $fixture | ConvertFrom-Json -AsHashtable
$catalog.plugins = @()
$catalog.versionHistory = @{}
$catalog.withdrawals = @()
$manifest = (Get-Content "$PSScriptRoot/packages.json" -Raw | ConvertFrom-Json).packages
if ($manifest.packageId -notcontains 'Musoq.DataSources.DotNetDiagnostics') {
    $manifest = @($manifest) + @{packageId='Musoq.DataSources.DotNetDiagnostics';slug='dotnet'}
}
foreach ($item in $manifest) {
    $id = $item.packageId
    $version = '1.0.0'
    $releaseTag = "$version-$id"
    $catalog.plugins += @{name=$id;shortName=$item.slug;tags=@($item.slug);description="Preserved $id";releaseTag=$releaseTag}
    $catalog.versionHistory[$id] = @{$version=@{releaseTag=$releaseTag;releaseDate='2026-01-01T00:00:00Z'}}
}
# Older catalog entries can have retained history without being installable plugins.
$historyOnly = '1.0.0-Musoq.DataSources.Archived'
$catalog.versionHistory['Musoq.DataSources.Archived'] = @{'1.0.0'=@{releaseTag=$historyOnly;releaseDate='2026-01-01T00:00:00Z'}}
$state.catalog = $catalog | ConvertTo-Json -Depth 20
$state.onlyTags = @($catalog.plugins.releaseTag) + $historyOnly + '2.0.0-alpha.1-Musoq.DataSources.Search'
$regenerated = Invoke-RegistryFixture -Regenerate
if ($regenerated.plugins.Count -ne $manifest.Count -or
    $regenerated.plugins.name -contains 'Musoq.DataSources.Archived' -or
    !$regenerated.versionHistory['Musoq.DataSources.Archived']['1.0.0'] -or
    ($regenerated.plugins | Where-Object name -eq 'Musoq.DataSources.DotNetDiagnostics').description -ne 'Preserved Musoq.DataSources.DotNetDiagnostics' -or
    ($regenerated.plugins | Where-Object name -eq 'Musoq.DataSources.Search').latestVersion -ne '1.0.0') {
    throw 'Regeneration lost catalog data or promoted an alpha over stable.'
}
$rollback = '2.0.0-alpha.1-Musoq.DataSources.Search'
$state.onlyTags = @($catalog.plugins.releaseTag) + $historyOnly
$failed = $false
try { Invoke-RegistryFixture -Regenerate | Out-Null } catch { $failed = $_ -match 'Lost history' }
if (!$failed) { throw 'Regeneration silently dropped an existing version.' }
& "$PSScriptRoot/../Update-PluginRegistry.ps1" -Repository example/datasources -RegenerateFromReleases -RemovedTag $rollback
if ($state.catalog.Contains($rollback)) { throw 'Rollback target remained visible.' }
Write-Host 'Registry lifecycle tests passed.'
