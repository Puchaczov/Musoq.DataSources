param()

$ErrorActionPreference = "Stop"

. "$PSScriptRoot/common/Plugin-Config.ps1"
. "$PSScriptRoot/common/DiagnosticArtifacts.ps1"
. "$PSScriptRoot/common/Plugin-Compatibility.ps1"
. "$PSScriptRoot/common/Plugin-ArtifactIntegrity.ps1"
. "$PSScriptRoot/common/Plugin-LicensePackaging.ps1"
. "$PSScriptRoot/common/CommandLineModule-Packaging.ps1"

function Assert-True {
    param(
        [bool]$Condition,
        [string]$Message
    )

    if (-not $Condition) {
        throw $Message
    }
}

function Assert-Equal {
    param(
        [object]$Expected,
        [object]$Actual,
        [string]$Message
    )

    if ($Expected -ne $Actual) {
        throw "$Message Expected '$Expected', got '$Actual'."
    }
}

function Assert-Throws {
    param(
        [scriptblock]$Action,
        [string]$Message
    )

    try {
        & $Action
    }
    catch {
        return
    }

    throw $Message
}

function Test-DiagnosticArtifacts {
    Assert-NoDiagnosticArtifacts -Paths @('src/Core.cs', 'examples/capture.sql', 'plugin.dll')
    foreach ($path in @('input.NETTRACE', 'dir/capture.midx-wal', 'x.midx-journal',
        'dir/file.midx-1.tmp', 'dump.DMP.gz', 'dir/core', 'core.123', 'a.gcdump',
        'foo.etlx', 'x.dump', 'x.nettrace.zip', 'sample.midx')) {
        Assert-Throws { Assert-NoDiagnosticArtifacts -Paths @('file.cs', $path) } "Accepted $path"
    }
}

function Test-SemVerValidation {
    Assert-True (Test-ValidVersion "1.2.3") "Stable SemVer should be valid."
    Assert-True (Test-ValidVersion "1.2.3-alpha") "Alpha SemVer should be valid."
    Assert-True (Test-ValidVersion "1.2.3-alpha.1") "Alpha dotted SemVer should be valid."
    Assert-True (Test-ValidVersion "1.2.3-beta.1") "Beta dotted SemVer should be valid."
    Assert-True (Test-ValidVersion "1.2.3-rc.1") "RC dotted SemVer should be valid."
    Assert-True (-not (Test-ValidVersion "1.2")) "Incomplete version should be invalid."
    Assert-True (-not (Test-ValidVersion "1.2.3+build.1")) "Build metadata is intentionally unsupported."
    Assert-True (-not (Test-ValidVersion "1.2.3-alpha.01")) "Leading-zero prerelease numeric identifiers should be invalid."
}

function Test-SemVerOrdering {
    Assert-True ((Compare-MusoqSemVer "1.2.3-alpha.1" "1.2.3-alpha.2") -lt 0) "alpha.1 should sort before alpha.2."
    Assert-True ((Compare-MusoqSemVer "1.2.3-beta.1" "1.2.3-alpha.9") -gt 0) "beta should sort after alpha."
    Assert-True ((Compare-MusoqSemVer "1.2.3-rc.1" "1.2.3") -lt 0) "rc should sort before stable."
    Assert-True ((Compare-MusoqSemVer "1.2.4-alpha.1" "1.2.3") -gt 0) "higher core version prerelease should sort after lower stable."
}

function Test-ReleaseTagParsing {
    $tag = New-MusoqPluginReleaseTag -Version "8.4.9-alpha.1" -PluginName "Musoq.DataSources.Json"
    Assert-Equal "8.4.9-alpha.1-Musoq.DataSources.Json" $tag "Release tag should preserve prerelease suffix."

    $parsed = ConvertFrom-MusoqPluginReleaseTag -ReleaseTag $tag
    Assert-Equal "8.4.9-alpha.1" $parsed.Version "Parsed tag should expose exact version."
    Assert-Equal "Musoq.DataSources.Json" $parsed.PluginName "Parsed tag should expose plugin name."
    Assert-Equal "alpha" $parsed.Channel "Parsed tag should expose prerelease channel."
    Assert-True $parsed.IsPrerelease "Parsed tag should mark prerelease."
}

function Test-RegistryProjectionWithStable {
    $versions = @{
        "8.4.8" = New-MusoqVersionHistoryEntry -ReleaseTag "8.4.8-Musoq.DataSources.Json" -ReleaseDate "2026-06-20T10:15:00Z" -Version "8.4.8"
        "8.4.9-alpha.1" = New-MusoqVersionHistoryEntry -ReleaseTag "8.4.9-alpha.1-Musoq.DataSources.Json" -ReleaseDate "2026-06-28T12:00:00Z" -Version "8.4.9-alpha.1"
        "8.4.9-beta.1" = New-MusoqVersionHistoryEntry -ReleaseTag "8.4.9-beta.1-Musoq.DataSources.Json" -ReleaseDate "2026-06-29T12:00:00Z" -Version "8.4.9-beta.1"
    }

    $projection = Get-MusoqPluginRegistryProjection -Versions $versions
    Assert-Equal "8.4.8" $projection.LatestVersion "latestVersion should remain stable when stable exists."
    Assert-Equal "8.4.8" $projection.LatestStableVersion "latestStableVersion should point to stable."
    Assert-Equal "8.4.9-beta.1" $projection.LatestPrereleaseVersion "latestPrereleaseVersion should be highest prerelease."
    Assert-Equal "8.4.9-alpha.1" $projection.Channels.alpha.version "alpha channel should point to latest alpha."
    Assert-Equal "8.4.9-beta.1" $projection.Channels.beta.version "beta channel should point to latest beta."
}

function Test-RegistryProjectionPrereleaseOnly {
    $versions = @{
        "8.4.9-alpha.1" = New-MusoqVersionHistoryEntry -ReleaseTag "8.4.9-alpha.1-Musoq.DataSources.Json" -ReleaseDate "2026-06-28T12:00:00Z" -Version "8.4.9-alpha.1"
        "8.4.9-beta.1" = New-MusoqVersionHistoryEntry -ReleaseTag "8.4.9-beta.1-Musoq.DataSources.Json" -ReleaseDate "2026-06-29T12:00:00Z" -Version "8.4.9-beta.1"
    }

    $projection = Get-MusoqPluginRegistryProjection -Versions $versions
    Assert-Equal "8.4.9-beta.1" $projection.LatestVersion "Prerelease-only plugins should use highest prerelease for discoverability."
    Assert-True ($null -eq $projection.LatestStableVersion) "Prerelease-only plugins should not have latestStableVersion."
    Assert-Equal "8.4.9-beta.1" $projection.LatestPrereleaseVersion "Prerelease-only latestPrereleaseVersion should be highest prerelease."
}

function Test-RollbackProjectionRecompute {
    $versions = @{
        "8.4.8" = New-MusoqVersionHistoryEntry -ReleaseTag "8.4.8-Musoq.DataSources.Json" -ReleaseDate "2026-06-20T10:15:00Z" -Version "8.4.8"
        "8.4.9-alpha.1" = New-MusoqVersionHistoryEntry -ReleaseTag "8.4.9-alpha.1-Musoq.DataSources.Json" -ReleaseDate "2026-06-28T12:00:00Z" -Version "8.4.9-alpha.1"
    }

    $versions.Remove("8.4.9-alpha.1")
    $projection = Get-MusoqPluginRegistryProjection -Versions $versions
    Assert-Equal "8.4.8" $projection.LatestVersion "Rollback recompute should keep remaining stable latest."
    Assert-True ($null -eq $projection.LatestPrereleaseVersion) "Rollback recompute should clear removed prerelease latest."
    Assert-True (-not $projection.Channels.ContainsKey("alpha")) "Rollback recompute should remove empty alpha channel."
}

function Test-PackageVersionTextPreservesPrerelease {
    $tempDir = Join-Path ([System.IO.Path]::GetTempPath()) "musoq-release-test-$([guid]::NewGuid().ToString('N'))"
    try {
        New-Item -ItemType Directory -Path $tempDir -Force | Out-Null
        $versionPath = Join-Path $tempDir "Version.txt"
        Set-Content -Path $versionPath -Value "1.2.3-alpha.1" -NoNewline
        Assert-Equal "1.2.3-alpha.1" ((Get-Content $versionPath -Raw).Trim()) "Version.txt should preserve prerelease suffix exactly."
    }
    finally {
        if (Test-Path $tempDir) {
            Remove-Item $tempDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

function Test-SyntheticRegistryJsonShape {
    $versions = @{
        "8.4.8" = New-MusoqVersionHistoryEntry -ReleaseTag "8.4.8-Musoq.DataSources.Json" -ReleaseDate "2026-06-20T10:15:00Z" -Version "8.4.8"
        "8.4.9-alpha.1" = New-MusoqVersionHistoryEntry -ReleaseTag "8.4.9-alpha.1-Musoq.DataSources.Json" -ReleaseDate "2026-06-28T12:00:00Z" -Version "8.4.9-alpha.1"
    }
    $projection = Get-MusoqPluginRegistryProjection -Versions $versions

    $registry = @{
        schemaVersion = "1.1"
        lastUpdated = "2026-06-28T12:00:00Z"
        repository = "https://github.com/Example/Musoq.DataSources.External"
        plugins = @(
            @{
                name = "Musoq.DataSources.Json"
                shortName = "json"
                description = "JSON datasource for Musoq."
                tags = @("json", "files", "datasource")
                latestVersion = $projection.LatestVersion
                releaseTag = $projection.ReleaseTag
                releaseDate = $projection.ReleaseDate
                latestStableVersion = $projection.LatestStableVersion
                latestPrereleaseVersion = $projection.LatestPrereleaseVersion
                channels = $projection.Channels
                artifacts = Get-ArtifactNames -ProjectName "Musoq.DataSources.Json"
            }
        )
        versionHistory = @{
            "Musoq.DataSources.Json" = $versions
        }
    }

    $json = $registry | ConvertTo-Json -Depth 20
    $parsed = $json | ConvertFrom-Json
    $rootReleaseDate = if ($parsed.plugins[0].releaseDate -is [DateTime]) {
        $parsed.plugins[0].releaseDate.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", [System.Globalization.CultureInfo]::InvariantCulture)
    } else {
        [string]$parsed.plugins[0].releaseDate
    }

    Assert-Equal "1.1" $parsed.schemaVersion "Synthetic registry should use schema 1.1."
    Assert-Equal "8.4.8" $parsed.plugins[0].latestVersion "latestVersion should stay stable in serialized JSON."
    Assert-Equal "8.4.8-Musoq.DataSources.Json" $parsed.plugins[0].releaseTag "Root releaseTag should stay stable in serialized JSON."
    Assert-Equal "2026-06-20T10:15:00Z" $rootReleaseDate "Root releaseDate should stay stable in serialized JSON."
    Assert-Equal "8.4.8" $parsed.plugins[0].latestStableVersion "latestStableVersion should serialize."
    Assert-Equal "8.4.9-alpha.1" $parsed.plugins[0].latestPrereleaseVersion "latestPrereleaseVersion should serialize."
    Assert-Equal "8.4.8" $parsed.plugins[0].channels.stable.version "stable channel should serialize."
    Assert-Equal "8.4.9-alpha.1" $parsed.plugins[0].channels.alpha.version "alpha channel should serialize."
    Assert-Equal $false $parsed.versionHistory.'Musoq.DataSources.Json'.'8.4.8'.isPrerelease "Stable history entry should serialize prerelease flag."
    Assert-Equal "alpha" $parsed.versionHistory.'Musoq.DataSources.Json'.'8.4.9-alpha.1'.channel "Prerelease history channel should serialize."
}

function Get-CurrentJsonReleaseTag {
    [xml]$project = Get-Content "$PSScriptRoot/../Musoq.DataSources.Json/Musoq.DataSources.Json.csproj"
    $version = [string](@($project.Project.PropertyGroup | Where-Object { $_.Version })[0].Version)
    return "$version-Musoq.DataSources.Json"
}

function Test-DatasourceReleaseValidation {
    $tag = Get-CurrentJsonReleaseTag
    $summary = & "$PSScriptRoot/release/Validate-Release.ps1" -Tag $tag -Json | ConvertFrom-Json
    Assert-Equal $tag $summary.tag "Datasource release validation should preserve tag."
    Assert-Equal "Musoq.DataSources.Json" $summary.packageId "Datasource release validation should resolve package id."
    Assert-Equal "stable" $summary.channel "Datasource release validation should resolve channel."

    Assert-Throws {
        & "$PSScriptRoot/release/Validate-Release.ps1" -Tag "3.0.1-alpha.1-Musoq.DataSources.AsyncRowsSource" | Out-Null
    } "Datasource release validation should reject helper packages."

    Assert-Throws {
        & "$PSScriptRoot/release/Validate-Release.ps1" -Tag "0.0.1-Musoq.DataSources.Json" | Out-Null
    } "Datasource release validation should reject version mismatches."
}

function Test-BatchDatasourceReleaseResolution {
    $tag = Get-CurrentJsonReleaseTag
    $jsonRelease = & "$PSScriptRoot/release/Resolve-BatchRelease.ps1" -Selection "json" -Json | ConvertFrom-Json
    Assert-Equal 1 @($jsonRelease).Count "Batch release selection should resolve one datasource."
    Assert-Equal $tag $jsonRelease[0].tag "Batch release selection should use current project version."

    $allReleases = & "$PSScriptRoot/release/Resolve-BatchRelease.ps1" -Selection "All" -Json | ConvertFrom-Json
    Assert-True (@($allReleases).Count -ge 1) "Batch release selection should resolve all datasource packages."

    Assert-Throws {
        & "$PSScriptRoot/release/Resolve-BatchRelease.ps1" -Selection "Musoq.DataSources.AsyncRowsSource" -Json | Out-Null
    } "Batch release selection should reject helper packages."
}

function Test-LocalDatasourcePublisherContract {
    $publisherPath = Join-Path $PSScriptRoot "Publish-LocalDataSources.ps1"
    Assert-True (Test-Path -LiteralPath $publisherPath -PathType Leaf) "Local datasource publisher script should exist."

    $publisher = Get-Content -LiteralPath $publisherPath -Raw
    Assert-True ($publisher -match '\$OutputDirectory\s*=') "Local datasource publisher should declare an output directory parameter."
    Assert-True ($publisher -match 'C:/Shared/Musoq\.DataSources') "Local datasource publisher should use the shared default output directory."
    Assert-True ($publisher -match 'Resolve-BatchRelease\.ps1') "Local datasource publisher should reuse batch selector resolution."
    Assert-True ($publisher -match 'Pack-Plugin\.ps1') "Local datasource publisher should reuse the standard plugin packer."
    Assert-True ($publisher -match 'Assert-ReleaseLicenseArtifacts\.ps1') "Local datasource publisher should validate embedded license artifacts."
    Assert-True ($publisher -match '\$slug') "Local datasource publisher should create per-slug output directories."

    foreach ($archiveName in @(
        'windows-x64\.zip',
        'linux-x64\.zip',
        'macos-arm64\.zip',
        'alpine-x64\.zip'
    )) {
        Assert-True ($publisher -match $archiveName) "Local datasource publisher should require the $archiveName archive."
    }

    Assert-True ($publisher -notmatch '(?im)\b(git|gh)\b') "Local datasource publisher must not invoke Git or GitHub tooling."
    Assert-True ($publisher -notmatch '(?im)dotnet\s+nuget\s+push') "Local datasource publisher must not push NuGet packages."
    Assert-True ($publisher -notmatch '(?im)registry[-\s]?upload|Update-PluginRegistry|Publish-Release|git\s+(commit|push|tag)') "Local datasource publisher must not publish releases or update the registry."

    $multiSelection = & (Join-Path $PSScriptRoot "release/Resolve-BatchRelease.ps1") -Selection "json,git" -Json | ConvertFrom-Json
    Assert-Equal 2 @($multiSelection).Count "Local datasource publisher should support multiple batch selectors."
    $selectedIds = @($multiSelection | ForEach-Object { [string]$_.packageId })
    Assert-True ($selectedIds -contains "Musoq.DataSources.Git") "Multiple selections should resolve the Git datasource."
    Assert-True ($selectedIds -contains "Musoq.DataSources.Json") "Multiple selections should resolve the JSON datasource."

    $tagSelection = & (Join-Path $PSScriptRoot "release/Resolve-BatchRelease.ps1") -Selection "10.0.15-Musoq.DataSources.Json" -Json | ConvertFrom-Json
    Assert-Equal "Musoq.DataSources.Json" $tagSelection[0].packageId "Exact current release tags should resolve to the datasource package."
}

function Test-PluginCompatibilityManifestGeneration {
    $compatibility = New-MusoqPluginCompatibility `
        -TargetFramework "net10.0" `
        -SchemaVersion "17.0.5-alpha.1" `
        -PluginsVersion "17.0.5-alpha.1"

    Assert-Equal 1 $compatibility.formatVersion "Compatibility format should be versioned."
    Assert-Equal "musoq-runtime-v2" $compatibility.runtimeFamily "Runtime family should identify runtime-v2."
    Assert-Equal "net10.0" $compatibility.targetFramework "Target framework should come from evaluated project data."
    Assert-Equal "17.0.5-alpha.1" $compatibility.hostPackages.'Musoq.Schema'.minimumVersionInclusive "Schema minimum should be the evaluated package version."
    Assert-Equal "18.0.0" $compatibility.hostPackages.'Musoq.Schema'.maximumVersionExclusive "Schema maximum should be the next major."
    Assert-Equal "17.0.5-alpha.1" $compatibility.hostPackages.'Musoq.Plugins'.minimumVersionInclusive "Plugins minimum should be the evaluated package version."
    Assert-Equal "18.0.0" $compatibility.hostPackages.'Musoq.Plugins'.maximumVersionExclusive "Plugins maximum should be the next major."

    Assert-Throws {
        New-MusoqPluginCompatibility -TargetFramework "net8.0" -SchemaVersion "17.0.5-alpha.1" -PluginsVersion "17.0.5-alpha.1" | Out-Null
    } "Unsupported target frameworks must fail packaging."
    Assert-Throws {
        New-MusoqPluginCompatibility -TargetFramework "net10.0" -SchemaVersion "invalid" -PluginsVersion "17.0.5-alpha.1" | Out-Null
    } "Malformed ABI versions must fail packaging."
    Assert-Throws {
        New-MusoqPluginCompatibility -TargetFramework "net10.0" -SchemaVersion "17.0.5-alpha.1" -PluginsVersion "17.0.1" | Out-Null
    } "Inconsistent ABI package versions must fail packaging."

    $systemProject = Join-Path $PSScriptRoot "../Musoq.DataSources.System/Musoq.DataSources.System.csproj"
    $evaluated = Get-MusoqPluginCompatibility -ProjectPath $systemProject
    Assert-Equal "17.1.0" $evaluated.hostPackages.'Musoq.Schema'.minimumVersionInclusive "Evaluated Schema version should be used."
    Assert-Equal "17.1.0" $evaluated.hostPackages.'Musoq.Plugins'.minimumVersionInclusive "Evaluated Plugins version should be used."
}

function Test-PluginDirectAssemblyReferenceGuard {
    $tempDir = Join-Path ([System.IO.Path]::GetTempPath()) "musoq-direct-reference-test-$([guid]::NewGuid().ToString('N'))"
    $parserProjectDir = Join-Path $tempDir "Musoq.Parser"
    $targetsProjectDir = Join-Path $tempDir "musoq.targets.fixture"
    $pluginProjectDir = Join-Path $tempDir "FixturePlugin"
    $isolatedDirectory = Join-Path $tempDir "isolated"
    try {
        New-Item -ItemType Directory -Path $parserProjectDir, $targetsProjectDir, $pluginProjectDir, $isolatedDirectory -Force | Out-Null
        Set-Content -LiteralPath (Join-Path $parserProjectDir "Musoq.Parser.csproj") -Encoding utf8NoBOM -Value @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <AssemblyName>Musoq.Parser</AssemblyName>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
</Project>
'@
        Set-Content -LiteralPath (Join-Path $parserProjectDir "Stub.cs") -Encoding utf8NoBOM -Value @'
namespace Musoq.Parser;
public sealed class Stub { }
'@
        Set-Content -LiteralPath (Join-Path $targetsProjectDir "TargetsFixture.csproj") -Encoding utf8NoBOM -Value @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <AssemblyName>musoq.targets.fixture</AssemblyName>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
</Project>
'@
        Set-Content -LiteralPath (Join-Path $targetsProjectDir "Stub.cs") -Encoding utf8NoBOM -Value @'
namespace Musoq.Targets;
public sealed class FixtureStub { }
'@
        Set-Content -LiteralPath (Join-Path $pluginProjectDir "FixturePlugin.csproj") -Encoding utf8NoBOM -Value @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <AssemblyName>FixturePlugin</AssemblyName>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../Musoq.Parser/Musoq.Parser.csproj" />
    <ProjectReference Include="../musoq.targets.fixture/TargetsFixture.csproj" />
  </ItemGroup>
</Project>
'@
        Set-Content -LiteralPath (Join-Path $pluginProjectDir "Plugin.cs") -Encoding utf8NoBOM -Value @'
public sealed class Plugin
{
    public Musoq.Parser.Stub? ParserReference { get; set; }
    public Musoq.Targets.FixtureStub? TargetsReference { get; set; }
}
'@

        $buildOutput = & dotnet build (Join-Path $pluginProjectDir "FixturePlugin.csproj") --configuration Release --nologo --verbosity quiet 2>&1
        if ($LASTEXITCODE -ne 0) {
            throw "Could not build the forbidden-reference fixture: $($buildOutput -join "`n")"
        }

        $builtEntryPoint = Join-Path $pluginProjectDir "bin/Release/net10.0/FixturePlugin.dll"
        Copy-Item -LiteralPath $builtEntryPoint -Destination (Join-Path $isolatedDirectory "FixturePlugin.dll")
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $isolatedDirectory "Musoq.Parser.dll"))) "Isolated fixture must not contain the referenced Parser DLL."
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $isolatedDirectory "musoq.targets.fixture.dll"))) "Isolated fixture must not contain the referenced Targets DLL."

        $failureMessage = $null
        try {
            Assert-MusoqPluginDirectAssemblyReferences -EntryPointPath (Join-Path $isolatedDirectory "FixturePlugin.dll")
        }
        catch {
            $failureMessage = $_.Exception.Message
        }

        Assert-True ($failureMessage -match "Musoq.Parser") "Direct-reference validation should reject a Parser reference even when its DLL is absent."
        Assert-True ($failureMessage -match "musoq.targets.fixture") "Targets references should be rejected without case-sensitive name matching."
        $packScript = Get-Content -LiteralPath (Join-Path $PSScriptRoot "Pack-Plugin.ps1") -Raw
        Assert-True ($packScript -match "Assert-MusoqPluginDirectAssemblyReferences") "Plugin packaging must run the direct-reference validation gate."
    }
    finally {
        if (Test-Path -LiteralPath $tempDir) {
            $resolvedTempDirectory = [System.IO.Path]::GetFullPath($tempDir)
            $expectedTempParent = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath()).TrimEnd(
                [System.IO.Path]::DirectorySeparatorChar,
                [System.IO.Path]::AltDirectorySeparatorChar)
            if ([System.IO.Path]::GetDirectoryName($resolvedTempDirectory) -ne $expectedTempParent -or
                [System.IO.Path]::GetFileName($resolvedTempDirectory) -notlike "musoq-direct-reference-test-*") {
                throw "Refusing to remove unexpected release-test directory '$resolvedTempDirectory'."
            }

            Remove-Item -LiteralPath $resolvedTempDirectory -Recurse -Force
        }
    }
}

function Test-PluginArtifactIntegrityMetadata {
    $tempDir = Join-Path ([System.IO.Path]::GetTempPath()) "musoq-integrity-test-$([guid]::NewGuid().ToString('N'))"
    try {
        New-Item -ItemType Directory -Path $tempDir -Force | Out-Null
        $compatibility = New-MusoqPluginCompatibility `
            -TargetFramework "net10.0" `
            -SchemaVersion "17.0.5-alpha.1" `
            -PluginsVersion "17.0.5-alpha.1"
        $compatibilityJson = ConvertTo-MusoqPluginCompatibilityJson -Compatibility $compatibility
        $artifactPaths = [ordered]@{}

        foreach ($platform in $script:MusoqRequiredArtifactPlatforms) {
            $packageDirectory = Join-Path $tempDir "package-$platform"
            $pluginDirectory = Join-Path $tempDir "plugin-$platform"
            New-Item -ItemType Directory -Path $packageDirectory, $pluginDirectory -Force | Out-Null
            [System.IO.File]::WriteAllText(
                (Join-Path $pluginDirectory $script:MusoqPluginCompatibilityFileName),
                $compatibilityJson,
                [System.Text.UTF8Encoding]::new($false))
            Set-Content -LiteralPath (Join-Path $pluginDirectory "payload-$platform.txt") -Value $platform -NoNewline
            $noticesDirectory = Join-Path $pluginDirectory "third-party-notices"
            New-Item -ItemType Directory -Path $noticesDirectory -Force | Out-Null
            Set-Content -LiteralPath (Join-Path $noticesDirectory "license.txt") -Value "MIT" -NoNewline
            Assert-MusoqPluginLicenseNotices -PluginDirectory $pluginDirectory -Context "$platform synthetic package" | Out-Null
            Compress-Archive -Path (Join-Path $pluginDirectory "*") -DestinationPath (Join-Path $packageDirectory "Plugin.zip") -Force
            Set-Content -LiteralPath (Join-Path $packageDirectory "Platform.txt") -Value $platform -NoNewline

            $artifactPath = Join-Path $tempDir "Musoq.DataSources.System-$platform.zip"
            Compress-Archive -Path (Join-Path $packageDirectory "*") -DestinationPath $artifactPath -Force
            $artifactPaths[$platform] = $artifactPath
        }

        $metadata = New-MusoqPluginReleaseMetadata `
            -PluginName "Musoq.DataSources.System" `
            -Version "8.0.3-alpha.4" `
            -ReleaseTag "8.0.3-alpha.4-Musoq.DataSources.System" `
            -ArtifactPaths $artifactPaths
        Assert-MusoqPluginReleaseMetadata -Metadata $metadata
        Assert-Equal 4 $metadata.artifacts.Count "Release metadata should contain all required platforms."

        foreach ($platform in $script:MusoqRequiredArtifactPlatforms) {
            $record = $metadata.artifacts[$platform]
            Assert-True ($record.sizeBytes -gt 0) "$platform should record artifact size."
            Assert-True ($record.md5 -cmatch '^[0-9a-f]{32}$') "$platform should record lowercase MD5."
            Assert-True ($record.sha256 -cmatch '^[0-9a-f]{64}$') "$platform should record lowercase SHA-256."
            Assert-MusoqArtifactMatchesRecord -Path $artifactPaths[$platform] -Expected $record -Context $platform | Out-Null
        }

        $metadataPath = Join-Path $tempDir $script:MusoqPluginReleaseMetadataFileName
        Write-MusoqImmutablePluginReleaseMetadata -Metadata $metadata -Path $metadataPath
        $roundTripped = Read-MusoqPluginReleaseMetadata -Path $metadataPath
        Assert-Equal "Musoq.DataSources.System" $roundTripped.plugin "Release metadata should preserve plugin identity."

        $changedMetadata = (ConvertTo-MusoqCanonicalReleaseMetadataJson -Metadata $metadata) | ConvertFrom-Json -Depth 100
        $changedMetadata.artifacts.'windows-x64'.md5 = "00000000000000000000000000000000"
        Assert-Throws {
            Write-MusoqImmutablePluginReleaseMetadata -Metadata $changedMetadata -Path $metadataPath
        } "An existing plugin/version/platform hash record must be immutable."

        Add-Content -LiteralPath $artifactPaths['windows-x64'] -Value "corruption" -NoNewline
        Assert-Throws {
            Assert-MusoqArtifactMatchesRecord `
                -Path $artifactPaths['windows-x64'] `
                -Expected $metadata.artifacts['windows-x64'] `
                -Context "corrupted artifact" | Out-Null
        } "Artifact verification must reject changed bytes."

        $publishScript = Get-Content -LiteralPath (Join-Path $PSScriptRoot "release/Publish-Release.ps1") -Raw
        Assert-True ($publishScript -notmatch '--clobber') "Datasource publishing must never clobber an existing release asset."
    }
    finally {
        if (Test-Path -LiteralPath $tempDir) {
            Remove-Item -LiteralPath $tempDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

function Test-Registry12RuntimeMetadataContract {
    $compatibility = New-MusoqPluginCompatibility `
        -TargetFramework "net10.0" `
        -SchemaVersion "17.0.5-alpha.1" `
        -PluginsVersion "17.0.5-alpha.1"
    $artifactIntegrity = [ordered]@{}
    foreach ($platform in $script:MusoqRequiredArtifactPlatforms) {
        $artifactIntegrity[$platform] = [ordered]@{
            fileName = "Musoq.DataSources.System-$platform.zip"
            sizeBytes = 123
            md5 = "0123456789abcdef0123456789abcdef"
            sha256 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"
        }
    }

    $legacyStable = New-MusoqVersionHistoryEntry `
        -ReleaseTag "8.0.0-Musoq.DataSources.System" `
        -ReleaseDate "2026-06-20T12:00:00Z" `
        -Version "8.0.0"
    $compatibleAlpha = New-MusoqVersionHistoryEntry `
        -ReleaseTag "8.0.3-alpha.4-Musoq.DataSources.System" `
        -ReleaseDate "2026-07-20T12:00:00Z" `
        -Version "8.0.3-alpha.4" `
        -RuntimeCompatibility $compatibility `
        -Artifacts $artifactIntegrity

    Assert-True (-not $legacyStable.ContainsKey('runtimeCompatibility')) "Legacy entries must remain visible without inferred compatibility."
    Assert-True (-not $legacyStable.ContainsKey('artifacts')) "Legacy entries must remain visible without inferred hashes."
    Assert-Equal "musoq-runtime-v2" $compatibleAlpha.runtimeCompatibility.runtimeFamily "Compatible history should carry runtime metadata."
    Assert-Equal 4 $compatibleAlpha.artifacts.Count "Compatible history should carry all platform hashes."

    $versions = @{
        "8.0.0" = $legacyStable
        "8.0.3-alpha.4" = $compatibleAlpha
    }
    $projection = Get-MusoqPluginRegistryProjection -Versions $versions
    $registry = [ordered]@{
        schemaVersion = "1.2"
        lastUpdated = "2026-07-20T12:00:00Z"
        repository = "https://github.com/Puchaczov/Musoq.DataSources"
        plugins = @([ordered]@{
            name = "Musoq.DataSources.System"
            shortName = "system"
            latestVersion = $projection.LatestVersion
            releaseTag = $projection.ReleaseTag
            releaseDate = $projection.ReleaseDate
            latestStableVersion = $projection.LatestStableVersion
            latestPrereleaseVersion = $projection.LatestPrereleaseVersion
            channels = $projection.Channels
            artifacts = Get-ArtifactNames -ProjectName "Musoq.DataSources.System"
        })
        versionHistory = @{
            "Musoq.DataSources.System" = $versions
        }
    }

    $parsed = ($registry | ConvertTo-Json -Depth 30) | ConvertFrom-Json -Depth 100
    Assert-Equal "1.2" $parsed.schemaVersion "Runtime metadata registry should use schema 1.2."
    Assert-Equal "8.0.0" $parsed.plugins[0].latestVersion "Legacy top-level resolution should remain on stable."
    Assert-Equal "8.0.0-Musoq.DataSources.System" $parsed.plugins[0].releaseTag "Legacy top-level release tag should remain stable."
    Assert-Equal "musoq-runtime-v2" $parsed.versionHistory.'Musoq.DataSources.System'.'8.0.3-alpha.4'.runtimeCompatibility.runtimeFamily "Compatible version metadata should serialize."
    Assert-Equal 123 $parsed.versionHistory.'Musoq.DataSources.System'.'8.0.3-alpha.4'.artifacts.'windows-x64'.sizeBytes "Artifact integrity should serialize."

    $updateScript = Get-Content -LiteralPath (Join-Path $PSScriptRoot "Update-PluginRegistry.ps1") -Raw
    Assert-True ($updateScript -match 'Read-MusoqPluginReleaseMetadata') "Registry regeneration must read immutable release metadata."
    Assert-True ($updateScript -notmatch 'Get-MusoqPluginCompatibility\s+-ProjectPath') "Registry regeneration must not infer historical compatibility from current projects."
}

function Test-RuntimeV2ReleaseTrain {
    $registryPath = Join-Path $PSScriptRoot "release/packages.json"
    $registry = Get-Content -LiteralPath $registryPath -Raw | ConvertFrom-Json
    $packages = @($registry.packages)
    Assert-Equal 17 $packages.Count "Runtime-v2 release train should contain all 17 datasource packages."

    $expectedVersions = @{
        'Musoq.DataSources.Archives' = '6.0.16'
        'Musoq.DataSources.CANBus' = '4.0.15'
        'Musoq.DataSources.Docker' = '5.0.15'
        'Musoq.DataSources.DotNetDiagnostics' = '0.0.1-alpha.1'
        'Musoq.DataSources.FlatFile' = '8.0.15'
        'Musoq.DataSources.Git' = '4.0.8'
        'Musoq.DataSources.GitHub' = '2.0.15'
        'Musoq.DataSources.Jira' = '2.0.15'
        'Musoq.DataSources.Json' = '10.0.15'
        'Musoq.DataSources.Ollama' = '5.0.15'
        'Musoq.DataSources.OpenAI' = '6.0.15'
        'Musoq.DataSources.Os' = '9.0.15'
        'Musoq.DataSources.Roslyn' = '3.0.16'
        'Musoq.DataSources.Search' = '2.0.0'
        'Musoq.DataSources.SeparatedValues' = '11.0.12'
        'Musoq.DataSources.System' = '8.0.15'
        'Musoq.DataSources.Time' = '8.0.15'
    }

    foreach ($package in $packages) {
        $version = [string]$package.version
        Assert-Equal $expectedVersions[[string]$package.packageId] $version "$($package.packageId) should use its expected release-train version."
        $projectPath = Join-Path $PSScriptRoot "../$($package.projectPath)"
        [xml]$project = Get-Content -LiteralPath $projectPath
        $projectVersion = [string](@($project.Project.PropertyGroup | Where-Object { $_.Version })[0].Version)
        Assert-Equal $version $projectVersion "$($package.packageId) project and release registry versions should match."
    }

    $roslyn = @($packages | Where-Object { $_.packageId -eq 'Musoq.DataSources.Roslyn' })
    Assert-Equal 1 $roslyn.Count "Runtime-v2 release train should contain exactly one Roslyn package."
    Assert-Equal "3.0.16" ([string]$roslyn[0].version) "Roslyn should use its stable release version."

    $search = @($packages | Where-Object { $_.packageId -eq 'Musoq.DataSources.Search' })
    Assert-Equal 1 $search.Count "Runtime-v2 release train should contain exactly one Search package."
    Assert-Equal "search" ([string]$search[0].slug) "Search should use the canonical release slug."
    Assert-Equal "2.0.0" ([string]$search[0].version) "Search should use its stable release version."
    Assert-Equal "Musoq.DataSources.Search/Musoq.DataSources.Search.csproj" ([string]$search[0].projectPath) "Search should point at the production project."

    $excludedProjects = @($packages | Where-Object {
        [string]$_.projectPath -match '(?i)(?:^|[\\/])[^\\/]*(?:\.Tests|\.Benchmarks)(?:[\\/]|$)'
    })
    Assert-Equal 0 $excludedProjects.Count "The unified release registry must not include test or benchmark projects."
}

function Test-OptionalNuGetPublicationPolicy {
    . "$PSScriptRoot/release/Release.Common.ps1"
    Set-StrictMode -Off

    $registryPath = Join-Path $PSScriptRoot "release/packages.json"
    $registry = Get-Content -LiteralPath $registryPath -Raw | ConvertFrom-Json
    $packages = @($registry.packages)

    Assert-Equal 17 $packages.Count "Publication policy should cover all datasource packages."

    $invalidPolicyEntries = @($packages | Where-Object {
        $property = $_.PSObject.Properties['publishToNuGet']
        $null -eq $property -or $property.Value -isnot [bool]
    })
    Assert-Equal 0 $invalidPolicyEntries.Count "Every datasource package should declare publishToNuGet as a JSON boolean."

    $search = @($packages | Where-Object packageId -eq 'Musoq.DataSources.Search')
    Assert-Equal 1 $search.Count "Publication policy should contain exactly one Search package."
    Assert-Equal $true ([bool]$search[0].publishToNuGet) "Search should publish to NuGet."

    $registryOnly = @($packages | Where-Object { -not $_.publishToNuGet })
    $nugetEnabled = @($packages | Where-Object { $_.publishToNuGet })
    Assert-Equal 0 $registryOnly.Count "All datasource packages should be NuGet-enabled."
    Assert-Equal 17 $nugetEnabled.Count "All datasource packages should publish to NuGet."

    $definitions = @(Get-ReleasePackages)
    $searchDefinition = @($definitions | Where-Object PackageId -eq 'Musoq.DataSources.Search')[0]
    Assert-Equal $true ([bool]$searchDefinition.PublishToNuGet) "Release package parsing should preserve Search=true."

    $searchTag = "$($search[0].version)-$($search[0].packageId)"
    $searchSummary = & "$PSScriptRoot/release/Validate-Release.ps1" -Tag $searchTag -Json | ConvertFrom-Json
    Assert-Equal $true ([bool]$searchSummary.publishToNuGet) "Release validation should expose Search=true."

    $jsonTag = Get-CurrentJsonReleaseTag
    $jsonSummary = & "$PSScriptRoot/release/Validate-Release.ps1" -Tag $jsonTag -Json | ConvertFrom-Json
    Assert-Equal $true ([bool]$jsonSummary.publishToNuGet) "Release validation should expose NuGet-enabled packages as true."

    $pushCalls = [Collections.Generic.List[string]]::new()
    $pushAction = {
        param($packageFile, $source, $apiKey)
        [void]$pushCalls.Add("$packageFile|$source|$apiKey")
        return 0
    }.GetNewClosure()

    Invoke-ReleaseNuGetPublication `
        -PublishToNuGet $false `
        -PackageFiles @('Search.nupkg', 'Search.snupkg') `
        -NuGetSource 'https://example.invalid' `
        -PushAction $pushAction
    Assert-Equal 0 $pushCalls.Count "Registry-only packages should not invoke NuGet pushes."

    Invoke-ReleaseNuGetPublication `
        -PublishToNuGet $true `
        -PackageFiles @('Json.nupkg', 'Json.snupkg') `
        -NuGetSource 'https://example.invalid' `
        -NuGetApiKey 'test-key' `
        -PushAction $pushAction
    Assert-Equal 2 $pushCalls.Count "NuGet-enabled packages should push both package files."

    $failureMessage = ''
    $failingPushAction = {
        param($packageFile, $source, $apiKey)
        return 17
    }
    try {
        Invoke-ReleaseNuGetPublication `
            -PublishToNuGet $true `
            -PackageFiles @('Json.nupkg') `
            -NuGetSource 'https://example.invalid' `
            -NuGetApiKey 'test-key' `
            -PackageId 'Musoq.DataSources.Json' `
            -Version '10.0.7-alpha.1' `
            -PushAction $failingPushAction
    }
    catch {
        $failureMessage = $_.Exception.Message
    }
    Assert-True ($failureMessage -match "package='Musoq\.DataSources\.Json 10\.0\.7-alpha\.1'") "NuGet failures should identify the package and version."
    Assert-True ($failureMessage -match "file='Json\.nupkg'") "NuGet failures should identify the package file."
    Assert-True ($failureMessage -match 'exitCode=17') "NuGet failures should expose the push exit code."

    Assert-Throws {
        Invoke-ReleaseNuGetPublication `
            -PublishToNuGet $true `
            -PackageFiles @('Json.nupkg') `
            -NuGetSource 'https://example.invalid' `
            -PushAction $pushAction
    } "NuGet-enabled packages should reject missing credentials."
}

function Test-PluginLicenseSnapshotPackagingContracts {
    $tempDir = Join-Path ([System.IO.Path]::GetTempPath()) "musoq-license-packaging-test-$([guid]::NewGuid().ToString('N'))"
    try {
        New-Item -ItemType Directory -Path $tempDir -Force | Out-Null

        $missingNoticesRoot = Join-Path $tempDir "missing"
        Assert-Throws {
            Assert-MusoqPluginLicenseNotices `
                -PluginDirectory $missingNoticesRoot `
                -Context "missing notices fixture" | Out-Null
        } "Missing third-party notices should fail validation."

        $emptyNoticesRoot = Join-Path $tempDir "empty"
        New-Item -ItemType Directory -Path (Join-Path $emptyNoticesRoot "third-party-notices") -Force | Out-Null
        Assert-Throws {
            Assert-MusoqPluginLicenseNotices `
                -PluginDirectory $emptyNoticesRoot `
                -Context "empty notices fixture" | Out-Null
        } "Empty third-party notices should fail validation."

        $validNoticesRoot = Join-Path $tempDir "valid"
        $validNoticesDirectory = Join-Path $validNoticesRoot "third-party-notices"
        New-Item -ItemType Directory -Path $validNoticesDirectory -Force | Out-Null
        Set-Content -LiteralPath (Join-Path $validNoticesDirectory "license.txt") -Value "MIT" -NoNewline
        $licenseMap = @{}
        Add-MusoqPluginLicenseMapEntry `
            -LicenseMap $licenseMap `
            -ProjectPath "fixture.csproj" `
            -LicenseDirectory $validNoticesDirectory
        Assert-Equal $validNoticesDirectory $licenseMap["fixture.csproj"] "Validated license notices should populate the project license map."

        Assert-Throws {
            Add-MusoqPluginLicenseMapEntry `
                -LicenseMap @{} `
                -ProjectPath "invalid.csproj" `
                -LicenseDirectory (Join-Path $emptyNoticesRoot "third-party-notices")
        } "License map population should reject unvalidated notices."

        $packScript = Get-Content -LiteralPath (Join-Path $PSScriptRoot "Pack-Plugin.ps1") -Raw
        Assert-True ($packScript -match "Get-DatasourcePackageDefinition") "Packaging should resolve projects from packages.json definitions."
        Assert-True ($packScript -match "Assert-LicenseSnapshots\.ps1") "Packaging should validate the matching committed license snapshot."
        Assert-True ($packScript -notmatch "nuget-license|LicenseGatherer|LinksCache|licenses-cache|Invoke-MusoqPluginLicenseGatherer") "Normal packaging must not invoke live license tooling or caches."

        $licensePackagingScript = Get-Content -LiteralPath (Join-Path $PSScriptRoot "common/Plugin-LicensePackaging.ps1") -Raw
        Assert-True ($licensePackagingScript -notmatch "nuget-license|LicenseGatherer|LinksCache|licenses-cache") "Normal packaging helpers must not retain live license tooling."
    }
    finally {
        if (Test-Path -LiteralPath $tempDir) {
            Remove-Item -LiteralPath $tempDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

function Test-RoslynReleaseWorkflowGates {
    $workflowPath = Join-Path $PSScriptRoot "../.github/workflows/release-datasource.yml"
    $workflow = Get-Content -LiteralPath $workflowPath -Raw

    Assert-True ($workflow -match 'dotnet build \$env:RELEASE_PROJECT_PATH') "Datasource releases should build the selected datasource before packaging."
    Assert-True ($workflow -notmatch 'dotnet test') "Datasource releases should rely on the branch Build workflow for solution tests."
    Assert-True ($workflow -notmatch 'release_(command_line_)?test_project_path') "Datasource releases should not carry redundant test-project plumbing."
    Assert-True ($workflow -match '\./scripts/Test-PluginReleaseScripts\.ps1') "Datasource releases should execute release-script tests."
    Assert-True ($workflow -match 'Pack four-RID release artifacts') "Datasource releases should identify four-RID packaging as a required gate."
    Assert-True ($workflow -match 'Smoke test four-RID release artifacts') "Datasource releases should identify four-RID smoke verification as a required gate."
    Assert-True ($workflow -match 'publish_to_nuget') "Datasource releases should expose the package NuGet publication policy."
    Assert-True ($workflow -match "needs\.validate-pack\.outputs\.publish_to_nuget == 'true'") "Datasource releases should condition NuGet credentials on the package policy."

    $batchWorkflowPath = Join-Path $PSScriptRoot "../.github/workflows/release-datasources-batch.yml"
    $batchWorkflow = Get-Content -LiteralPath $batchWorkflowPath -Raw
    Assert-True ($batchWorkflow -match 'dotnet build Musoq\.DataSources\.sln') "Batch datasource releases should build the solution before packaging."
    Assert-True ($batchWorkflow -notmatch 'dotnet test') "Batch datasource releases should rely on the branch Build workflow for solution tests."
    Assert-True ($batchWorkflow -match 'requires_nuget') "Batch datasource releases should expose whether selected packages need NuGet."
    Assert-True ($batchWorkflow -match "needs\.validate-pack\.outputs\.requires_nuget == 'true'") "Batch datasource releases should condition NuGet credentials on selected package policies."
    Assert-True ($batchWorkflow -match 'fast_track') "Batch datasource releases should expose a fast-track mode."
    Assert-True ($batchWorkflow -match 'SkipSmokeTest') "Batch fast-track publication should skip the duplicate publish-time smoke gate."
    Assert-True ($batchWorkflow -match 'Batch packaging failed') "Batch packaging failures should include release identity context."
    Assert-True ($batchWorkflow -match 'Batch publication failed') "Batch publication failures should include release identity context."
}

function Test-PluginToolingWorkflowGates {
    $manifestPath = Join-Path $PSScriptRoot "../.config/dotnet-tools.json"
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    Assert-Equal "4.0.16" ([string]$manifest.tools.'nuget-license'.version) "Plugin tooling should pin nuget-license 4.0.16."
    Assert-True (@($manifest.tools.'nuget-license'.commands) -contains "nuget-license") "Plugin tooling should expose the nuget-license command."

    $restoreScript = Get-Content -LiteralPath (Join-Path $PSScriptRoot "Restore-PluginTooling.ps1") -Raw
    Assert-True ($restoreScript -match '--tool-path') "Plugin tooling should be installed into a runner-local tool path."
    Assert-True ($restoreScript -match 'GITHUB_PATH') "Plugin tooling should persist its path for later workflow steps."
    Assert-True ($restoreScript -match 'Get-Command\s+nuget-license') "Plugin tooling setup should verify the installed command."
    Assert-True ($restoreScript -match '--version') "Plugin tooling setup should verify the installed command version."

    $refreshScript = Get-Content -LiteralPath (Join-Path $PSScriptRoot "release/Update-LicenseSnapshots.ps1") -Raw
    Assert-True ($refreshScript -match 'Restore-PluginTooling\.ps1') "Snapshot refresh should provision the pinned license tool explicitly."
    Assert-True ($refreshScript -match '4\.0\.16|nuget-license') "Snapshot refresh should use the pinned nuget-license tool."

    $workflowPaths = @(
        "../.github/workflows/release-datasource.yml",
        "../.github/workflows/release-datasources-batch.yml",
        "../.github/workflows/validate-plugin-packages.yml"
    )
    foreach ($relativePath in $workflowPaths) {
        $workflowPath = Join-Path $PSScriptRoot $relativePath
        $workflow = Get-Content -LiteralPath $workflowPath -Raw
        Assert-True ($workflow -notmatch 'Restore-PluginTooling\.ps1') "Ordinary packaging workflow '$relativePath' must not provision live license tooling."
        Assert-True ($workflow -match 'Assert-LicenseSnapshots\.ps1') "Packaging workflow '$relativePath' should validate committed license snapshots."
        Assert-True ($workflow -match 'Assert-ReleaseLicenseArtifacts\.ps1') "Packaging workflow '$relativePath' should validate embedded license snapshot artifacts."
    }
}

function Test-RepositoryLicenseSnapshots {
    $packagesPath = Join-Path $PSScriptRoot "release/packages.json"
    $packages = @((Get-Content -LiteralPath $packagesPath -Raw | ConvertFrom-Json).packages)
    $snapshotRoot = Join-Path $PSScriptRoot "../licenses/release"
    Assert-True (Test-Path -LiteralPath $snapshotRoot -PathType Container) "Committed datasource license snapshot root should exist."

    & (Join-Path $PSScriptRoot "release/Assert-LicenseSnapshots.ps1") `
        -PluginName All `
        -RepositoryRoot (Join-Path $PSScriptRoot "..") `
        -SnapshotRoot $snapshotRoot `
        -ValidatePackageGraph | Out-Null

    $expectedIds = @($packages | ForEach-Object { [string]$_.packageId })
    $actualIds = @(Get-ChildItem -LiteralPath $snapshotRoot -Directory | ForEach-Object { $_.Name })
    Assert-Equal $expectedIds.Count $actualIds.Count "Committed license snapshot count should match packages.json."
    if (Compare-Object -ReferenceObject @($expectedIds | Sort-Object) -DifferenceObject @($actualIds | Sort-Object)) {
        throw "Committed license snapshot directories should match packages.json exactly."
    }
}

function Test-ReleaseLicenseArchiveContracts {
    $tempDir = Join-Path ([System.IO.Path]::GetTempPath()) "musoq-license-archive-test-$([guid]::NewGuid().ToString('N'))"
    $packageId = "Musoq.DataSources.Json"
    $repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
    $snapshotDirectory = Join-Path $repositoryRoot "licenses/release/$packageId"
    try {
        $assetsDirectory = Join-Path $tempDir "assets"
        $pluginRoot = Join-Path $tempDir "plugin"
        $outerRoot = Join-Path $tempDir "outer"
        $pluginZipPath = Join-Path $tempDir "Plugin.zip"
        New-Item -ItemType Directory -Force -Path $assetsDirectory, $pluginRoot, $outerRoot | Out-Null

        Copy-Item `
            -LiteralPath (Join-Path $snapshotDirectory "third-party-notices") `
            -Destination $pluginRoot `
            -Recurse `
            -Force
        Set-Content -LiteralPath (Join-Path $pluginRoot "SyntheticPlugin.dll") -Value "plugin" -NoNewline
        Compress-Archive `
            -Path @(Get-ChildItem -LiteralPath $pluginRoot -Force | Select-Object -ExpandProperty FullName) `
            -DestinationPath $pluginZipPath `
            -Force

        $artifactNames = @(
            "$packageId-windows-x64.zip",
            "$packageId-linux-x64.zip",
            "$packageId-macos-arm64.zip",
            "$packageId-alpine-x64.zip"
        )
        foreach ($artifactName in $artifactNames) {
            Copy-Item -LiteralPath $pluginZipPath -Destination (Join-Path $outerRoot "Plugin.zip") -Force
            Compress-Archive `
                -Path @(Get-ChildItem -LiteralPath $outerRoot -Force | Select-Object -ExpandProperty FullName) `
                -DestinationPath (Join-Path $assetsDirectory $artifactName) `
                -Force
        }

        & (Join-Path $PSScriptRoot "release/Assert-ReleaseLicenseArtifacts.ps1") `
            -PluginName $packageId `
            -RepositoryRoot $repositoryRoot `
            -AssetsDirectory $assetsDirectory `
            -ExpectedArchiveCount 4 | Out-Null

        Set-Content -LiteralPath (Join-Path $pluginRoot "third-party-notices/unexpected.txt") -Value "unexpected" -NoNewline
        Compress-Archive `
            -Path @(Get-ChildItem -LiteralPath $pluginRoot -Force | Select-Object -ExpandProperty FullName) `
            -DestinationPath $pluginZipPath `
            -Force
        Copy-Item -LiteralPath $pluginZipPath -Destination (Join-Path $outerRoot "Plugin.zip") -Force
        Compress-Archive `
            -Path @(Get-ChildItem -LiteralPath $outerRoot -Force | Select-Object -ExpandProperty FullName) `
            -DestinationPath (Join-Path $assetsDirectory $artifactNames[0]) `
            -Force

        Assert-Throws {
            & (Join-Path $PSScriptRoot "release/Assert-ReleaseLicenseArtifacts.ps1") `
                -PluginName $packageId `
                -RepositoryRoot $repositoryRoot `
                -AssetsDirectory $assetsDirectory `
                -ExpectedArchiveCount 4 | Out-Null
        } "Archive validation should reject a license inventory that differs from the committed snapshot."
    }
    finally {
        if (Test-Path -LiteralPath $tempDir) {
            Remove-Item -LiteralPath $tempDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

function Test-CommandLineModuleManifestContract {
    $tempDir = Join-Path ([System.IO.Path]::GetTempPath()) "musoq-command-module-test-$([guid]::NewGuid().ToString('N'))"
    try {
        New-Item -ItemType Directory -Path $tempDir -Force | Out-Null
        Set-Content -LiteralPath (Join-Path $tempDir "Example.CommandLineArguments.dll") -Value "assembly" -NoNewline
        Set-Content -LiteralPath (Join-Path $tempDir "Example.CommandLineArguments.pdb") -Value "symbols" -NoNewline
        $definition = [PSCustomObject]@{
            formatVersion = 1
            moduleId = "example.command-line"
            moduleVersion = "1.2.3"
            entryAssembly = "Example.CommandLineArguments.dll"
            framework = [PSCustomObject]@{
                packageId = "Musoq.CommandLine"
                versionRange = "[0.0.1,0.1.0)"
            }
            requiredInvocationItems = @([PSCustomObject]@{
                name = "example.transport.v1"
                contract = "transport-v1"
            })
        }

        $written = Write-MusoqCommandLineModuleManifest -Definition $definition -ModuleDirectory $tempDir
        Assert-Equal 2 @($written.files).Count "Manifest should hash the complete module closure."
        $read = Read-MusoqCommandLineModuleManifest -ModuleDirectory $tempDir
        Assert-Equal "example.command-line" $read.moduleId "Manifest should preserve module identity."
        Assert-Equal "[0.0.1,0.1.0)" $read.framework.versionRange "Manifest should preserve the framework range."

        Add-Content -LiteralPath (Join-Path $tempDir "Example.CommandLineArguments.dll") -Value "corruption" -NoNewline
        Assert-Throws {
            Read-MusoqCommandLineModuleManifest -ModuleDirectory $tempDir | Out-Null
        } "Manifest validation should reject changed module bytes."

        $roslynProject = Join-Path $PSScriptRoot "../Musoq.DataSources.Roslyn.CommandLineArguments/Musoq.DataSources.Roslyn.CommandLineArguments.csproj"
        $roslyn = Read-MusoqCommandLineModuleDefinition -ProjectPath $roslynProject
        Assert-Equal "musoq.datasource.roslyn" $roslyn.moduleId "Roslyn should declare its stable module ID."
        Assert-Equal "musoq.datasource.http-request.v2" $roslyn.requiredInvocationItems[0].name "Roslyn should declare its callback requirement."
    }
    finally {
        if (Test-Path -LiteralPath $tempDir) {
            Remove-Item -LiteralPath $tempDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

function Test-RegistryTags {
    $project = Get-Item "$PSScriptRoot/../Musoq.DataSources.DotNetDiagnostics/Musoq.DataSources.DotNetDiagnostics.csproj"
    $metadata = Get-ProjectMetadata -Project $project
    Assert-Equal "diagnostics,dotnet,eventpipe,profiling" ($metadata.Tags -join ",") "Space-separated project tags must remain searchable."

    foreach ($case in @(
        @{ input = ""; expected = "[]" }
        @{ input = "musoq dotnet-core"; expected = "[]" }
        @{ input = "Musoq;SQL"; expected = '["sql"]' }
        @{ input = "sql, Git; git-hub`tFILES"; expected = '["sql","git","git-hub","files"]' }
    )) {
        $tags = @(Get-RegistryTags -PackageTags $case.input)
        Assert-Equal $case.expected (ConvertTo-Json -InputObject $tags -Compress) "Incorrect registry tag array."
    }

    $catalog = Get-Content "$PSScriptRoot/release/packages.json" -Raw | ConvertFrom-Json
    $plugins = foreach ($package in $catalog.packages) {
        $project = Get-Item "$PSScriptRoot/../$($package.projectPath)"
        $metadata = Get-ProjectMetadata -Project $project
        @{ name = $project.BaseName; tags = $metadata.Tags }
    }
    Assert-True ($plugins.Count -gt 0) "Project discovery must return plugins."
    Assert-RegistryTagArrays -RegistryJson (@{ plugins = @($plugins) } | ConvertTo-Json -Depth 6)
    foreach ($invalid in @('"sql"', 'null', '[1]', '[""]', '[null]', '{}')) {
        Assert-Throws { Assert-RegistryTagArrays -RegistryJson ('{"plugins":[{"name":"broken","tags":' + $invalid + '}]}') } "Reject malformed tags $invalid."
    }
}

Test-RegistryTags
Test-DiagnosticArtifacts
Test-SemVerValidation
Test-SemVerOrdering
Test-ReleaseTagParsing
Test-RegistryProjectionWithStable
Test-RegistryProjectionPrereleaseOnly
Test-RollbackProjectionRecompute
Test-PackageVersionTextPreservesPrerelease
Test-SyntheticRegistryJsonShape
Test-DatasourceReleaseValidation
Test-BatchDatasourceReleaseResolution
Test-LocalDatasourcePublisherContract
Test-OptionalNuGetPublicationPolicy
Test-PluginCompatibilityManifestGeneration
Test-PluginDirectAssemblyReferenceGuard
Test-PluginArtifactIntegrityMetadata
Test-PluginLicenseSnapshotPackagingContracts
Test-Registry12RuntimeMetadataContract
& "$PSScriptRoot/release/Test-RegistryPolicy.ps1"
Test-RuntimeV2ReleaseTrain
& (Join-Path $PSScriptRoot "release/Test-SearchReleaseRegistry.ps1") | Out-Null
Test-RoslynReleaseWorkflowGates
Test-PluginToolingWorkflowGates
Test-CommandLineModuleManifestContract
& (Join-Path $PSScriptRoot "release/Test-LicenseSnapshotContracts.ps1")
Test-RepositoryLicenseSnapshots
Test-ReleaseLicenseArchiveContracts

& (Join-Path $PSScriptRoot 'release/Test-PathPrivacy.ps1')
Write-Host "Plugin release script tests passed." -ForegroundColor Green
# Expected failing child commands must not leak their exit code into GitHub Actions' PowerShell wrapper.
exit 0
