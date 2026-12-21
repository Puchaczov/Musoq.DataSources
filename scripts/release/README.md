# Datasource release maintenance

Run the commands from the repository root. The package specifications describe the format that consumers receive.

## Set datasource registry policy

Edit [registry-policy.json](registry-policy.json) on the publishing repository's
default branch. Key each entry by the full package identity. An omitted entry
or flag defaults to false. For example, to badge one package and withdraw
another, use the following shape.

```json
{
  "Musoq.DataSources.Example": { "experimental": true },
  "Musoq.DataSources.Retired": { "withdrawn": true }
}
```

Set `experimental` independently of version channels. Set `withdrawn` to remove
the package and its installable history from the catalog. Restore it by
removing that flag or setting it to false. Retain the project and its release
assets so the registry can reconstruct the eligible history.

After merging the policy, publish the refreshed catalog from the repository
root with an authorized GitHub CLI identity. This command replaces the public
catalog and does not require new release tags.

```powershell
./scripts/Update-PluginRegistry.ps1 -Repository Puchaczov/Musoq.DataSources -RegenerateFromReleases
```

Batch publication and rollback regeneration also fetch the
default branch policy. If the file cannot be read or validated, correct the
file or repository access before retrying. Check both the public entries
and the withdrawal records against the [registry contract](../../MusoqDotnetPluginsZipSpecification.md).
The [consumer fixture](fixtures/registry-lifecycle.json) uses synthetic artifact
metadata for testing catalog readers.

## Publish from a qualified branch

Name stable branches `release/17.2.1` and prereleases `release/18.0.0-alpha.1`,
`release/18.0.0-beta.1` or `release/18.0.0-rc.1`, substituting the batch
version. Keep each datasource's own version in the package manifest.

Use [Release Datasources Batch](../../.github/workflows/release-datasources-batch.yml)
for a single datasource, a subset or the full catalog. Run the helper from a
clean Git checkout of the intended commit with PowerShell 7.3 or later, .NET 10 and an
authenticated GitHub CLI. It dispatches a real Actions run even for a dry run.

| Selection | Eligible branches |
| --- | --- |
| Every selected version is alpha | `main` or `release/<semver>` |
| Any beta, RC, stable or other non-alpha version | `release/<semver>` |

1. Keep each project's `Version` and [packages.json](packages.json) in sync.
   Preserve independent version numbers, prerelease suffixes and the boolean
   `publishToNuGet` for each package. Exclude NuGet-only helpers. Refresh
   affected snapshots as described below.
2. Push the candidate branch when authorized. Keep its tip fixed during
   qualification and publication. The latest matching push run of
   [Build](../../.github/workflows/dotnetcore.yml) must pass both
   `Build (windows-latest)` and `Build (ubuntu-latest)` on that branch and
   commit. A pull request run cannot qualify a release. The helper waits up to
   30 minutes for missing or pending evidence. Inspect a failed or cancelled
   run before trying again.
3. Preview the selection locally, then dispatch a read-only dry run. The
   helper defaults to the current branch and local `HEAD`. Use `-Branch` to
   select another remote branch at that same commit.

```powershell
$sha = git rev-parse HEAD
./scripts/release/Resolve-BatchRelease.ps1 -Selection 'json,git' -Json
./scripts/release/Invoke-ReleaseBatch.ps1 -Selection 'json,git' -ExpectedSha $sha -DryRun
```

Use a quoted string for lists in PowerShell. Separate slugs, full package
IDs, suffixes or exact project-version tags with commas or whitespace.
Duplicates resolve once in manifest order. `All` must appear alone and
includes every package registered on the branch. Dry runs pack and smoke-test
every selected version, including existing releases. Review the resolved
selection, workflow commit and output before publication.

### Publish and verify

After approval, use the same selection and SHA. This command can create
public versions, GitHub releases and tags, and replace the registry asset.

```powershell
./scripts/release/Invoke-ReleaseBatch.ps1 -Selection 'json,git' -ExpectedSha $sha -Publish
```

For a single datasource use `-Selection json`. For the entire catalog use
`-Selection All`. In Actions select the branch, set `selection` and provide
the full lowercase `expected_sha`. Set `dry_run=false` only to publish.
Keep `skip_existing=true` for normal use. To reject existing releases, set
it to false or use `-FailIfExisting`. Never push release tags manually.

The local helper waits for the exact push Build. Actions checks that evidence
immediately. A direct dispatch with missing or pending evidence fails. Dry
runs stop after packaging and smoke tests.

The protected publisher checks the whole selection before writing. It
submits all enabled NuGet packages and symbols in manifest order, creates
GitHub releases at the qualified commit, checks the seven asset names, sizes
and SHA-256 digests, then updates the registry once. Registry-only packages
retain the package, symbols, four ZIPs and `plugin-release-metadata.json` on
GitHub. Avoid concurrent batch, rollback and manual registry writes.

### Verify availability locally

A green publish job means the submissions and registry update succeeded.
NuGet can still be indexing. `-Publish` automatically runs the
[local verifier](Verify-ReleaseBatch.ps1) after Actions finishes. Keep the
terminal open until it reports the verified receipt. Only the local machine
waits for indexing.

After a direct Actions dispatch, a local interruption or an indexing timeout,
run the following read-only command with the actual run ID. It cannot
dispatch a workflow or upload packages.

```powershell
./scripts/release/Verify-ReleaseBatch.ps1 -RunId 123456789
```

The verifier checks the Build attempt, original bundle, public GitHub bytes,
runtime compatibility, registry history and exact NuGet versions. It compares
downloaded NuGet contents with the GitHub package, allowing a repository
signature. It uses five workers and polls only outstanding packages every
ten seconds with a shared 30-minute deadline. Override `-Workers`,
`-PollSeconds` and `-TimeoutSeconds` locally. Transient reads have three
retries. A timeout lists the outstanding versions and leaves progress on disk.

Keep `.artifacts/publication/<run-id>/` or the equivalent directory under
`-OutputRoot`. Use the same root when resuming. Workflow artifacts expire
after one day, so download and preserve evidence promptly.

| Evidence | Meaning |
| --- | --- |
| `publication-partial.json` | Hosted work stopped. Inspect individual package and symbol outcomes before recovery. |
| `publication-submitted.json` | Hosted work finished. `Published` packages may still be `Indexing`. |
| `original/` and `verified/` | Qualified artifacts and cached public downloads. The verifier checks hashes before reuse. |
| `verification-progress.json` | Local GitHub and NuGet results for each version. |
| `publication-complete.json` | Local verification succeeded. Check the SHA, registry digest and every `Verified` result. |

Older hosted runs can provide `publication-complete.json` as their original
receipt. The verifier preserves it as submission evidence before recording
local results. For legacy history comparison retain the pre-release catalog
as `publication-before.json` in the run directory.

### Recover a failed hosted publication

Inspect `publication-receipt-<attempt>`, the original bundle, actual tags,
assets and feed state. A missing download during indexing does not establish
that an upload failed. Never redispatch solely to check visibility.

| Observed state | Action |
| --- | --- |
| Accepted package, rejected symbol submission | Resume with original evidence. The accepted package is skipped. |
| Missing GitHub assets after submission | Resume the original selection to fill gaps and reconcile all registry entries. |
| Complete release at an older commit | `All` preserves it. An explicit selection rejects a conflicting tag target. |
| Uncertain submission, missing recovery evidence or conflicting contents | Stop and reconcile the remote state. Preserve immutable versions and original files. |

For a failed publication, keep the same repository, branch tip, SHA and
ordered selection. Replace the ID below with the source run ID. Omit
`-FailIfExisting` so completed releases can participate in reconciliation.
This command starts another production run and requires publication authority.

```powershell
./scripts/release/Invoke-ReleaseBatch.ps1 -Selection 'json,git' -ExpectedSha $sha -ResumeRunId 123456789 -Publish
```

For an authorized withdrawal of a specific release, preview
[rollback](../../.github/workflows/rollback-release.yml) with the exact tag
and `dry_run=true`. Applying it deletes that GitHub release and rebuilds the
catalog. The Git tag and published NuGet version remain.

### Enable publication in a repository

- Install the workflows on the default branch and update every publishing
  branch before dispatching. Retire older tag-triggered workflows and check
  which refs can use `nuget-production`.
- Configure the environment reviewers and branch restrictions. Grant Actions
  read access to both jobs. Only the publisher needs contents write access
  and an OIDC token. Configure NuGet Trusted Publishing for the batch workflow
  and `NUGET_USER`, or provide the `NUGET_MUSOQ_KEY` fallback.
- Check both hosted Build jobs and run an authorized hosted dry run before
  the first live dispatch. Keep the default branch policy accessible to
  maintenance branches, including branches with a smaller package list.

## License Snapshots and Explicit Refresh

Datasource release packages consume committed license snapshots. Each registered
package has a directory under `licenses/release/<PackageId>/` containing the
manifest, the package's own `license.txt`, the dependency report, and the
`third-party-notices` files copied into `Plugin.zip`. The root `license.txt` is
snapshot provenance and is intentionally not added to the existing `Plugin.zip`
layout.

Normal `Pack-Plugin.ps1`, `Pack-Release.ps1`, and release workflows validate and
copy these files offline. They do not invoke `nuget-license`, the bundled
`Musoq.LicensesGatherer`, license URL resolution, `LinksCache.json`, or a
license download cache. NuGet restore remains a normal build prerequisite and
may still require package feeds; license retrieval itself is not part of that
path.

### Refreshing snapshots

Live license resolution is available only through the explicit refresh command:

```powershell
pwsh ./scripts/release/Update-LicenseSnapshots.ps1 -PluginName All
pwsh ./scripts/release/Update-LicenseSnapshots.ps1 -PluginName Musoq.DataSources.Json
```

The refresh script provisions the repository-pinned `nuget-license` 4.0.16,
uses only the bundled gatherer, validates the staged report and hashes, and
replaces a snapshot only after validation succeeds. The committed
`LinksManual.json` and any committed static `licenses/*.txt` overrides are
inputs to the snapshot manifest.

Refresh working data is transient and must not be committed:

- `.artifacts/license-refresh/` contains per-refresh working directories and the
  runner-local tooling installation.
- `.licenses-cache/` and `LinksCache.json` contain downloaded text or resolved
  URL caches when a refresh uses them.
- Other generated refresh output belongs under ignored build/artifact paths.

`Assert-LicenseSnapshots.ps1` fails closed when a snapshot is missing,
abbreviated, malformed, tampered with, generated for a different package or
version, has a stale dependency graph/input hash, or records a different tool
or bundled gatherer. `Assert-ReleaseLicenseArtifacts.ps1` additionally checks
that every four-RID archive contains exactly the committed
`third-party-notices` inventory with matching sizes and SHA-256 hashes.

Changes to a registered project, package version, transitive dependency graph,
manual link mapping, static license override, pinned tool, or bundled gatherer
therefore require an explicit snapshot refresh before packaging can pass.

## Reusing the release scripts

Follow the [third-party repository checklist](../../MusoqThirdPartyDatasourceRepositorySetup.md)
for required files, package metadata and repository-specific settings. Pass
`-Repository owner/repo` to the helper when using another repository.

## Compiler paths

Build in Release configuration before packing with `--no-build`.
The SDK maps the checkout to /_/ even in staged copies without Git metadata.
The package cache maps to /_/packages/ before the broader checkout rule.
Use a local Debug build for breakpoints against physical source paths.

Run pwsh ./scripts/release/Test-PathPrivacy.ps1 for the regression fixtures.
To inspect an artifact independently, run
pwsh ./scripts/release/Assert-PathPrivacy.ps1 -Path <artifact>.
Check both NuGet and symbol packages. Plugin ZIPs include a nested archive.
Reports under .artifacts/path-privacy/reports/<sha256>.json identify affected entries
without printing physical build paths. Rebuild the owning project or replace a
precompiled dependency with a clean version, then repack and recheck the archive.
Upstream debug paths are informational. Preserve the original signed binaries.

## Qualify the Core 18 alpha batch locally

Use a clean checkout of the candidate commit with the .NET 10 SDK and PowerShell 7.2
or later on Windows. Save a copy of the current registry outside the checkout
or in the ignored artifacts directory. Use a new directory for each run.

```powershell
New-Item -ItemType Directory -Force .artifacts/alpha
gh release download plugin-registry --pattern plugin-registry.json --output .artifacts/alpha/before.json --repo Puchaczov/Musoq.DataSources
./scripts/qualification/Test-LocalAlphaBatch.ps1 -RegistrySnapshot .artifacts/alpha/before.json -EvidenceDirectory .artifacts/alpha/run-1
```

The check compares each package to its latest stable major, builds the solution,
packs all release assets and verifies the bundle digest. It projects the new alpha
channels in memory, checks the platform archives and runs a separate NuGet
consumer with a fresh package cache. Review `qualification.json`,
`projections.json`, `nuget/qualification.json` and the per-provider logs.
Keep this evidence local. A later publication requires branch qualification
and fresh remote checks for the same commit.
