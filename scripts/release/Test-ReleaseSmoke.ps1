[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)]
    [string]$Tag,
    [string]$ArtifactDirectory = ".artifacts/release"
)

. (Join-Path $PSScriptRoot "Release.Common.ps1")
. (Join-Path $PSScriptRoot "../common/DiagnosticArtifacts.ps1")
. (Join-Path $PSScriptRoot "../common/Plugin-Compatibility.ps1")
. (Join-Path $PSScriptRoot "../common/Plugin-ArtifactIntegrity.ps1")
. (Join-Path $PSScriptRoot "../common/CommandLineModule-Packaging.ps1")

$release = Resolve-DatasourceReleaseTag -Tag $Tag
$repositoryRoot = Get-ReleaseRepositoryRoot
$resolvedArtifactDirectory = if ([System.IO.Path]::IsPathRooted($ArtifactDirectory)) {
    [System.IO.Path]::GetFullPath($ArtifactDirectory)
}
else {
    [System.IO.Path]::GetFullPath((Join-Path $repositoryRoot $ArtifactDirectory))
}

if (-not (Test-Path -LiteralPath $resolvedArtifactDirectory)) {
    throw "Artifact directory was not found: $resolvedArtifactDirectory"
}

$nupkgPath = Join-Path $resolvedArtifactDirectory "nupkgs/$($release.PackageId).$($release.Version).nupkg"
$snupkgPath = Join-Path $resolvedArtifactDirectory "nupkgs/$($release.PackageId).$($release.Version).snupkg"

if (-not (Test-Path -LiteralPath $nupkgPath)) {
    throw "NuGet package was not found: $nupkgPath"
}

if (-not (Test-Path -LiteralPath $snupkgPath)) {
    throw "Symbol package was not found: $snupkgPath"
}

function Test-NuGetPackage {
    param(
        [Parameter(Mandatory=$true)]
        [string]$PackagePath
    )

    $tempDirectory = Join-Path ([System.IO.Path]::GetTempPath()) "musoq-nupkg-smoke-$([guid]::NewGuid().ToString('N'))"
    try {
        New-Item -ItemType Directory -Force -Path $tempDirectory | Out-Null
        Expand-Archive -LiteralPath $PackagePath -DestinationPath $tempDirectory -Force
        if ($release.PackageId -eq 'Musoq.DataSources.DotNetDiagnostics') {
            Assert-NoDiagnosticArtifacts -Paths (Get-ChildItem -LiteralPath $tempDirectory -Recurse -Force -File).FullName
        }
        $nuspec = Get-ChildItem -LiteralPath $tempDirectory -Filter "*.nuspec" | Select-Object -First 1
        if (-not $nuspec) {
            throw "NuGet package is missing nuspec: $PackagePath"
        }

        [xml]$nuspecXml = Get-Content -LiteralPath $nuspec.FullName
        $id = [string]$nuspecXml.package.metadata.id
        $version = [string]$nuspecXml.package.metadata.version
        if ($id -ne $release.PackageId) {
            throw "NuGet package id '$id' does not match '$($release.PackageId)'."
        }

        if ($version -ne $release.Version) {
            throw "NuGet package version '$version' does not match '$($release.Version)'."
        }

        $privateHelpers = @('Musoq.DataSources.AsyncRowsSource', 'Musoq.DataSources.LLMHelpers')
        foreach ($dependency in $nuspecXml.SelectNodes("//*[local-name()='dependency']")) {
            if ([string]$dependency.id -in $privateHelpers) {
                throw "NuGet package exposes unpublished implementation helper '$($dependency.id)': $PackagePath"
            }
        }

        if ([IO.Path]::GetExtension($PackagePath) -eq '.nupkg') {
            [xml]$project = Get-Content -LiteralPath $release.FullProjectPath -Raw
            foreach ($reference in $project.SelectNodes("//*[local-name()='ProjectReference']")) {
                $helper = [IO.Path]::GetFileNameWithoutExtension(([string]$reference.Include).Replace("\", "/"))
                if ($helper -in $privateHelpers -and
                    -not (Test-Path -LiteralPath (Join-Path $tempDirectory "lib/net10.0/$helper.dll"))) {
                    throw "NuGet package omits implementation helper '$helper.dll': $PackagePath"
                }
            }
        }
    }
    finally {
        if (Test-Path -LiteralPath $tempDirectory) {
            Remove-Item -LiteralPath $tempDirectory -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

function Test-PluginPackage {
    param(
        [Parameter(Mandatory=$true)]
        [string]$PackagePath
    )

    $hostProvidedAssemblies = @(
        "Musoq.Schema.dll",
        "Musoq.Plugins.dll",
        "Musoq.Parser.dll",
        "Musoq.Converter.dll",
        "Musoq.Evaluator.dll"
    )

    $tempDirectory = Join-Path ([System.IO.Path]::GetTempPath()) "musoq-plugin-smoke-$([guid]::NewGuid().ToString('N'))"
    $outerDirectory = Join-Path $tempDirectory "outer"
    $pluginDirectory = Join-Path $tempDirectory "plugin"

    try {
        New-Item -ItemType Directory -Force -Path $outerDirectory | Out-Null
        New-Item -ItemType Directory -Force -Path $pluginDirectory | Out-Null
        Expand-Archive -LiteralPath $PackagePath -DestinationPath $outerDirectory -Force
        if ($release.PackageId -eq 'Musoq.DataSources.DotNetDiagnostics') {
            Assert-NoDiagnosticArtifacts -Paths (Get-ChildItem -LiteralPath $outerDirectory -Recurse -Force -File).FullName
        }

        $entryPointFile = Join-Path $outerDirectory "EntryPoint.txt"
        $libraryNameFile = Join-Path $outerDirectory "LibraryName.txt"
        $versionFile = Join-Path $outerDirectory "Version.txt"
        $pluginZipFile = Join-Path $outerDirectory "Plugin.zip"

        foreach ($requiredFile in @($entryPointFile, $libraryNameFile, $versionFile, $pluginZipFile)) {
            if (-not (Test-Path -LiteralPath $requiredFile)) {
                throw "Plugin package is missing required file '$([System.IO.Path]::GetFileName($requiredFile))': $PackagePath"
            }
        }

        $entryPoint = (Get-Content -LiteralPath $entryPointFile -Raw).Trim()
        $libraryName = (Get-Content -LiteralPath $libraryNameFile -Raw).Trim()
        $version = (Get-Content -LiteralPath $versionFile -Raw).Trim()

        if ($libraryName -ne $release.PackageId) {
            throw "LibraryName.txt '$libraryName' does not match '$($release.PackageId)'."
        }

        if ($version -ne $release.Version) {
            throw "Version.txt '$version' does not match '$($release.Version)'."
        }

        if ([string]::IsNullOrWhiteSpace($entryPoint)) {
            throw "EntryPoint.txt is empty: $PackagePath"
        }

        Expand-Archive -LiteralPath $pluginZipFile -DestinationPath $pluginDirectory -Force
        if ($release.PackageId -eq 'Musoq.DataSources.DotNetDiagnostics') {
            Assert-NoDiagnosticArtifacts -Paths (Get-ChildItem -LiteralPath $pluginDirectory -Recurse -Force -File).FullName
        }
        Assert-MusoqPluginLicenseNotices -PluginDirectory $pluginDirectory -Context $PackagePath | Out-Null

        $entryPointPath = Join-Path $pluginDirectory $entryPoint
        if (-not (Test-Path -LiteralPath $entryPointPath)) {
            throw "Plugin.zip is missing entry point DLL '$entryPoint': $PackagePath"
        }
        Assert-MusoqPluginDirectAssemblyReferences -EntryPointPath $entryPointPath

        $xmlDocumentation = [System.IO.Path]::ChangeExtension($entryPoint, ".xml")
        if (-not (Test-Path -LiteralPath (Join-Path $pluginDirectory $xmlDocumentation))) {
            throw "Plugin.zip is missing XML documentation '$xmlDocumentation': $PackagePath"
        }

        foreach ($assembly in $hostProvidedAssemblies) {
            if (@(Get-ChildItem -LiteralPath $pluginDirectory -Recurse -File -Filter $assembly).Count -gt 0) {
                throw "Plugin.zip contains host-provided assembly '$assembly': $PackagePath"
            }
        }

        $targetsAssemblies = @(Get-ChildItem -LiteralPath $pluginDirectory -Recurse -File -Filter "Musoq.Targets.*.dll")
        if ($targetsAssemblies.Count -gt 0) {
            throw "Plugin.zip contains host-provided Musoq.Targets assembly '$($targetsAssemblies[0].Name)': $PackagePath"
        }
        $embeddedCommandLineFiles = @(Get-ChildItem -LiteralPath $pluginDirectory -Recurse -File | Where-Object {
            $_.Name -eq 'Musoq.CommandLine.dll' -or $_.Name -like '*.CommandLineArguments.*'
        })
        if ($embeddedCommandLineFiles.Count -gt 0) {
            throw "Plugin.zip contains command-line module or host ABI files: $PackagePath"
        }

        if ($release.PackageId -eq 'Musoq.DataSources.Roslyn') {
            $modulesRoot = Join-Path $outerDirectory $script:MusoqCommandLineModulesDirectoryName
            if (-not (Test-Path -LiteralPath $modulesRoot -PathType Container)) {
                throw "Roslyn package is missing $($script:MusoqCommandLineModulesDirectoryName): $PackagePath"
            }
            $moduleDirectories = @(Get-ChildItem -LiteralPath $modulesRoot -Directory)
            if ($moduleDirectories.Count -ne 1 -or $moduleDirectories[0].Name -ne 'musoq.datasource.roslyn') {
                throw "Roslyn package must contain exactly the musoq.datasource.roslyn command module: $PackagePath"
            }
            $moduleManifest = Read-MusoqCommandLineModuleManifest -ModuleDirectory $moduleDirectories[0].FullName
            if ($moduleManifest.entryAssembly -ne 'Musoq.DataSources.Roslyn.CommandLineArguments.dll' -or
                $moduleManifest.framework.versionRange -ne '[0.0.1,0.1.0)' -or
                @($moduleManifest.requiredInvocationItems).Count -ne 1 -or
                $moduleManifest.requiredInvocationItems[0].name -ne 'musoq.datasource.http-request.v2' -or
                $moduleManifest.requiredInvocationItems[0].contract -ne 'http-request-v2') {
                throw "Roslyn command-line module manifest has an unexpected contract: $PackagePath"
            }
        }

        if ($release.PackageId -eq 'Musoq.DataSources.DotNetDiagnostics') {
            $module = Join-Path $outerDirectory "$script:MusoqCommandLineModulesDirectoryName/musoq.datasource.dotnet"
            $manifest = Read-MusoqCommandLineModuleManifest -ModuleDirectory $module
            if ($manifest.entryAssembly -ne 'Musoq.DataSources.DotNetDiagnostics.CommandLineArguments.dll' -or
                $manifest.moduleVersion -ne $release.Version -or @($manifest.requiredInvocationItems).Count -ne 0) {
                throw "Unexpected .NET diagnostics command module contract: $PackagePath"
            }
            foreach ($folder in $module, $pluginDirectory) {
                foreach ($dll in 'Microsoft.Diagnostics.Runtime.dll','Microsoft.Diagnostics.Tracing.TraceEvent.dll','Microsoft.Data.Sqlite.dll') {
                    if (-not (Test-Path -LiteralPath (Join-Path $folder $dll))) { throw "Missing $dll in $folder" }
                }
                $native = @(Get-ChildItem -LiteralPath $folder -File | Where-Object Name -in @(
                    'e_sqlite3.dll','libe_sqlite3.so','libe_sqlite3.dylib'))
                if ($native.Count -ne 1) { throw "Expected one platform SQLite library in $folder" }
            }
        }

        $compatibilityPath = Join-Path $pluginDirectory $script:MusoqPluginCompatibilityFileName
        $compatibility = Read-MusoqPluginCompatibilityManifest -Path $compatibilityPath
        $schemaRange = $compatibility.hostPackages.'Musoq.Schema'
        $pluginsRange = $compatibility.hostPackages.'Musoq.Plugins'
        if ($schemaRange.minimumVersionInclusive -ne "17.2.0" -or
            $pluginsRange.minimumVersionInclusive -ne "17.2.0" -or
            $schemaRange.maximumVersionExclusive -ne "18.0.0" -or
            $pluginsRange.maximumVersionExclusive -ne "18.0.0") {
            throw "Plugin compatibility manifest does not match the supported runtime-v2 ABI: $PackagePath"
        }
    }
    finally {
        if (Test-Path -LiteralPath $tempDirectory) {
            Remove-Item -LiteralPath $tempDirectory -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

foreach ($file in @($nupkgPath, $snupkgPath)) {
    & (Join-Path $PSScriptRoot 'Assert-PathPrivacy.ps1') -Path $file
}
Test-NuGetPackage -PackagePath $nupkgPath

$releaseManifestPath = Join-Path $resolvedArtifactDirectory "release-artifacts.json"
if (-not (Test-Path -LiteralPath $releaseManifestPath)) {
    throw "Release artifact manifest was not found: $releaseManifestPath"
}

$releaseManifest = Get-Content -LiteralPath $releaseManifestPath -Raw | ConvertFrom-Json -Depth 100
$metadataPath = [string]$releaseManifest.pluginReleaseMetadata
if ([string]::IsNullOrWhiteSpace($metadataPath)) {
    throw "Release artifact manifest is missing pluginReleaseMetadata."
}

$metadata = Read-MusoqPluginReleaseMetadata -Path $metadataPath
if ($metadata.plugin -ne $release.PackageId -or $metadata.version -ne $release.Version -or $metadata.releaseTag -ne $release.Tag) {
    throw "Plugin release metadata identity does not match release '$Tag'."
}
if ($null -eq $releaseManifest.pluginArtifactIntegrity -or $null -eq $releaseManifest.runtimeCompatibility) {
    throw "Release artifact manifest is missing compatibility or integrity metadata."
}
if (-not (Test-MusoqCompatibilityEqual -Left $metadata.runtimeCompatibility -Right $releaseManifest.runtimeCompatibility)) {
    throw "Release artifact manifest compatibility differs from public release metadata."
}

foreach ($artifactEntry in (Get-ArtifactNames -ProjectName $release.PackageId).GetEnumerator()) {
    $artifactName = $artifactEntry.Value
    $pluginPackagePath = Join-Path $resolvedArtifactDirectory "plugins/$artifactName"
    if (-not (Test-Path -LiteralPath $pluginPackagePath)) {
        throw "Plugin package was not found: $pluginPackagePath"
    }

    & (Join-Path $PSScriptRoot 'Assert-PathPrivacy.ps1') -Path $pluginPackagePath
    Test-PluginPackage -PackagePath $pluginPackagePath
    $artifactRecord = $metadata.artifacts.($artifactEntry.Key)
    $localManifestRecord = $releaseManifest.pluginArtifactIntegrity.($artifactEntry.Key)
    foreach ($propertyName in @("fileName", "sizeBytes", "md5", "sha256")) {
        if ($artifactRecord.$propertyName -cne $localManifestRecord.$propertyName) {
            throw "Release artifact manifest $($artifactEntry.Key) $propertyName differs from public release metadata."
        }
    }
    Assert-MusoqArtifactMatchesRecord `
        -Path $pluginPackagePath `
        -Expected $artifactRecord `
        -Context "$($release.PackageId) $($release.Version) $($artifactEntry.Key)" | Out-Null

    $embeddedCompatibility = Get-MusoqPluginPackageCompatibility -PackagePath $pluginPackagePath
    if (-not (Test-MusoqCompatibilityEqual -Left $metadata.runtimeCompatibility -Right $embeddedCompatibility)) {
        throw "Plugin package compatibility differs from release metadata: $pluginPackagePath"
    }
}

& (Join-Path $PSScriptRoot "Assert-ReleaseLicenseArtifacts.ps1") `
    -PluginName $release.PackageId `
    -RepositoryRoot $repositoryRoot `
    -AssetsDirectory (Join-Path $resolvedArtifactDirectory "plugins") `
    -ExpectedArchiveCount 4 | Out-Null

Write-Host "Release smoke test passed for $Tag." -ForegroundColor Green
