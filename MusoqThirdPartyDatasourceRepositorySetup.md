# Third-Party Datasource Repository Setup

This guide describes how to reuse the Musoq datasource release tooling in another GitHub repository. The scripts are producer-side only: they build plugin zip packages, publish NuGet packages for real datasource plugins, create GitHub releases, and publish a `plugin-registry.json` file that Musoq hosts can consume by URL.

## Required Repository Shape

Use plugin project names that match the datasource plugin name:

```text
Musoq.DataSources.Weather/
  Musoq.DataSources.Weather.csproj
```

Each real datasource project must implement a schema and include package metadata:

```xml
<PropertyGroup>
  <TargetFramework>net10.0</TargetFramework>
  <Version>1.2.3-alpha.1</Version>
  <Description>Weather datasource for Musoq.</Description>
  <PackageTags>musoq,datasource,weather,runtime-v2</PackageTags>
  <GenerateDocumentationFile>true</GenerateDocumentationFile>
  <GeneratePackageOnBuild>true</GeneratePackageOnBuild>
</PropertyGroup>
```

Supported versions are SemVer without build metadata:

- `1.2.3`
- `1.2.3-alpha`
- `1.2.3-alpha.1`
- `1.2.3-beta.1`
- `1.2.3-rc.1`

Use the channel spelling `alpha`, `beta`, `rc`, or stable with no suffix. `alfa` is not a supported channel token.

## Files to copy and adapt

Copy the producer scripts, supporting tools and workflows together.

```text
scripts/common
scripts/release
scripts/Pack-Plugin.ps1
scripts/Update-PluginRegistry.ps1
scripts/Restore-PluginTooling.ps1
scripts/Test-PluginReleaseScripts.ps1
scripts/Test-DiagnosticArtifacts.ps1
.config/dotnet-tools.json
tools/dotnet/LicenseGatherer
LinksManual.json
.github/workflows/dotnetcore.yml
.github/workflows/release-datasources-batch.yml
.github/workflows/rollback-release.yml
.github/workflows/validate-plugin-packages.yml
```

Adjust the solution name in the workflows and `Get-SolutionRoot` in
`scripts/common/Plugin-Config.ps1`. Adapt the sample package names, solution
tests, diagnostic checks, license inputs and compatibility assertions to your
projects. Keep the two Build job names in sync with
`scripts/release/Qualification.ps1`. Keep NuGet-only helpers outside the
plugin manifest. Review [activation and recovery](scripts/release/README.md)
before enabling production access.

## Committed License Snapshots

Keep one committed snapshot for every package in `scripts/release/packages.json`
under `licenses/release/<PackageId>/`. Normal plugin packaging validates the
snapshot and copies only its `third-party-notices` directory into `Plugin.zip`;
it does not resolve license URLs or require `nuget-license` on `PATH`.

Refresh snapshots explicitly when a project, dependency graph, package version,
manual link, static license override, pinned tool, or bundled gatherer changes:

```powershell
.\scripts\release\Update-LicenseSnapshots.ps1 -PluginName All
```

The refresh command provisions the exact `nuget-license` 4.0.16 tool and uses
the bundled gatherer. It stages and validates output before replacing the
committed snapshot. `Assert-LicenseSnapshots.ps1` rejects missing, stale,
abbreviated, malformed, or tampered data. Refresh caches and working files live
under `.artifacts/license-refresh/`, `.licenses-cache/`, and ignored
`LinksCache.json`; none belong in source control. Archive validation also
checks every four-RID package against the snapshot's file sizes and SHA-256
hashes.

## Release Package Registry

Update `scripts/release/packages.json` after copying the scripts. It must contain only real datasource plugin projects, not tests, helpers, shared libraries, or common packages:

```json
{
  "packages": [
    {
      "slug": "weather",
      "packageId": "Musoq.DataSources.Weather",
      "version": "1.2.3-alpha.1",
      "publishToNuGet": true,
      "projectPath": "Musoq.DataSources.Weather/Musoq.DataSources.Weather.csproj"
    }
  ]
}
```

The validation script rejects tags for projects that are not listed here.

## GitHub Inputs

The workflow takes the repository identity from `GITHUB_REPOSITORY`.
For local dispatch always supply `-Repository owner/repo`. Grant preparation
`contents: read` and `actions: read`. Grant only the protected publication job
the following permissions.

```yaml
permissions:
  actions: read
  contents: write
  id-token: write
```

Use a protected environment for publishing and rollback. This repository uses `nuget-production`.

Supported secrets:

- `NUGET_USER` for NuGet Trusted Publishing.
- `NUGET_MUSOQ_KEY` only when Trusted Publishing is not available.
- `GITHUB_TOKEN` is provided by GitHub Actions for release and registry assets.

Registry authentication is handled by the consuming Musoq host, not by this producer repository.

## Release Matrix

The default package matrix is:

| RID | Registry Platform | Registry Architecture |
|-----|-------------------|-----------------------|
| `win-x64` | `windows` | `x64` |
| `linux-x64` | `linux` | `x64` |
| `osx-arm64` | `macos` | `arm64` |
| `linux-musl-x64` | `alpine` | `x64` |

Artifacts are named:

```text
Musoq.DataSources.Weather-windows-x64.zip
Musoq.DataSources.Weather-linux-x64.zip
Musoq.DataSources.Weather-macos-arm64.zip
Musoq.DataSources.Weather-alpine-x64.zip
```

Release tags are path-safe and include the exact version:

```text
1.2.3-Musoq.DataSources.Weather
1.2.3-alpha.1-Musoq.DataSources.Weather
```

## Dispatch a release

Push the candidate to a `release/<semver>` branch. Use `main` only for an
alpha-only selection. Use the same checkout to preview the package and
dispatch a hosted dry run. Replace `owner/repo` with your repository.

```powershell
$sha = git rev-parse HEAD
./scripts/release/Resolve-BatchRelease.ps1 -Selection weather -Json
./scripts/release/Invoke-ReleaseBatch.ps1 -Repository owner/repo -Selection weather -ExpectedSha $sha -DryRun
```

Require successful Windows and Ubuntu push builds on that branch at the
exact commit. Inspect the dry run, then publish the same selection when
approved.

```powershell
./scripts/release/Invoke-ReleaseBatch.ps1 -Repository owner/repo -Selection weather -ExpectedSha $sha -Publish
```

The workflow creates tags during publication. Use a quoted comma-separated
list to release several packages, or `All` for the branch catalog. Both
NuGet files remain GitHub assets even when `publishToNuGet` is false.
The hosted job finishes after submission, asset checks and one registry
update. The helper uses PowerShell 7.3 or later to verify downloads and wait
for NuGet indexing locally. After a successful direct dispatch or interrupted
local check, substitute your run ID and repository in this read-only command.

```powershell
./scripts/release/Verify-ReleaseBatch.ps1 -Repository owner/repo -RunId 123456789
```

Keep the [verification and recovery instructions](scripts/release/README.md)
with the scripts. Require the local `publication-complete.json` before
announcing availability. An indexing delay requires only local verification.

## Rollback

Rollback is explicit and tag-scoped. The workflow first validates in dry-run mode. To apply rollback, dispatch `rollback-release.yml` with the exact release tag and `dry_run` set to `false`.

Local dry run:

```powershell
.\scripts\release\Rollback-Release.ps1 -Tag 1.2.3-alpha.1-Musoq.DataSources.Weather -Repository owner/repo
```

Local apply:

```powershell
.\scripts\release\Rollback-Release.ps1 -Tag 1.2.3-alpha.1-Musoq.DataSources.Weather -Repository owner/repo -Apply
```

Rollback deletes the GitHub release for that exact tag and regenerates `plugin-registry.json` from the remaining releases. The Git tag and any NuGet publication remain.

## Registry URL

After the workflow publishes `plugin-registry`, consumers can add:

```text
https://github.com/{owner}/{repo}/releases/download/plugin-registry/plugin-registry.json
```

The registry keeps stable clients compatible by preserving `latestVersion`, `releaseTag`, `releaseDate`, `artifacts`, and `versionHistory`. Channel-aware clients can also use `latestStableVersion`, `latestPrereleaseVersion`, and `channels`.

## Local Validation

Before publishing:

```powershell
dotnet restore --nologo
dotnet build -c Release --no-restore
dotnet test -c Release --no-build
.\scripts\release\Validate-Release.ps1 -Tag 1.2.3-alpha.1-Musoq.DataSources.Weather
.\scripts\release\Pack-Release.ps1 -Tag 1.2.3-alpha.1-Musoq.DataSources.Weather -OutputPath .artifacts/release
.\scripts\release\Test-ReleaseSmoke.ps1 -Tag 1.2.3-alpha.1-Musoq.DataSources.Weather -ArtifactDirectory .artifacts/release
```

Then inspect one generated zip:

- outer zip contains `EntryPoint.txt`, `LibraryName.txt`, `Version.txt`, `Platform.txt`, `Architecture.txt`, and `Plugin.zip`
- `Version.txt` matches the exact project `<Version>`
- inner `Plugin.zip` contains the main DLL and XML docs
- host-provided Musoq assemblies are not included
