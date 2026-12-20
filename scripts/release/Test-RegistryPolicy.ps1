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
    switch ("$($args[0]) $($args[1])") {
        'api repos/example/datasources/contents/scripts/release/registry-policy.json' { return $state.policy }
        'api --paginate' {
            $state.scans++
            return @('1.0.0-Musoq.DataSources.Json', '1.1.0-Musoq.DataSources.Git',
                '1.2.0-beta.1-Musoq.DataSources.Os', '1.0.0-Musoq.DataSources.Search',
                '2.0.0-Musoq.DataSources.Search')
        }
        'release view' { return '{"createdAt":"2026-06-20T10:15:00Z","assets":[]}' }
        'release download' { Set-Content -LiteralPath 'plugin-registry.json' -Value $state.catalog }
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
Write-Host 'Registry lifecycle tests passed.'
