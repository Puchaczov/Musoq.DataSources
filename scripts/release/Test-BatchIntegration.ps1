# Run with pwsh -File after a Release build. All publication and feed operations are local fixtures.
[CmdletBinding()]
param([string]$Selection = 'json')
. "$PSScriptRoot/Release.Common.ps1"
$root = Join-Path ([IO.Path]::GetTempPath()) "release-integration-$([guid]::NewGuid())"
$catalog = @(Get-ReleasePackages | Where-Object Slug -eq $Selection)
if ($catalog.Count -ne 1) { throw 'Select exactly one package slug.' }
$fixture = @{
    folder=$root; sha=Get-CandidateSha; branch='release/18.0.0-alpha.1'; version=$catalog[0].Version
    tag="$($catalog[0].Version)-$($catalog[0].PackageId)"; published=$false; pushes=0; updates=0
    dotnet=(Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
}
$settings = @{
    GITHUB_SHA=$fixture.sha;GITHUB_REF_TYPE='branch';GITHUB_REF_NAME=$fixture.branch
    GITHUB_EVENT_NAME='workflow_dispatch';GITHUB_RUN_ID='300';GITHUB_RUN_ATTEMPT='1';GITHUB_REPOSITORY='example/repo'
    GITHUB_API_URL='https://example.invalid';GITHUB_OUTPUT="$root/output";GH_TOKEN='fixture'
    BATCH_EXPECTED_SHA=$fixture.sha;BATCH_SELECTION=$Selection;BATCH_SKIP_EXISTING='true'
    BATCH_DRY_RUN='true';BATCH_RESUME='';BATCH_DIGEST='';NUGET_MUSOQ_KEY='fixture';TRUSTED_NUGET_API_KEY=''
}
$previous = @{}
function dotnet {
    if ($args[0] -eq 'nuget') {
        if ($args[1] -ne 'push' -or $env:BATCH_DRY_RUN -ne 'false') { throw 'Unexpected NuGet command.' }
        $fixture.pushes++
        $global:LASTEXITCODE=0
    } else { & $fixture.dotnet @args }
}
function Invoke-RestMethod($Uri,$OutFile,$Headers,[switch]$SkipHttpErrorCheck,$StatusCodeVariable,$TimeoutSec) {
    if ($fixture.pushes -and $Uri -like 'https://api.nuget.org/*') { throw 'Hosted feed check after submission.' }
    if ($OutFile) {
        $status = if ($fixture.published) {200} else {404}
        Set-Variable -Name $StatusCodeVariable -Value $status -Scope 1
        if ($fixture.published) { Copy-Item "$($fixture.folder)/remote/*.nupkg" $OutFile -Force }
        return
    }
    $status = if ($fixture.published) {200} else {404}
    Set-Variable -Name $StatusCodeVariable -Value $status -Scope 1
    if ($status -eq 404) { return }
    if ($Uri -like '*/actions/runs/300') {
        return @{id=300;run_attempt=1;repository=@{full_name='example/repo'};head_repository=@{full_name='example/repo'}
            head_branch=$fixture.branch;head_sha=$fixture.sha;event='workflow_dispatch';status='completed'
            path='.github/workflows/release-datasources-batch.yml'}
    }
    if ($Uri -like '*/git/ref/tags/*') { return @{object=@{type='commit';sha=$fixture.sha}} }
    if ($Uri -like '*/releases/tags/*') { return $fixture.release }
    if ($Uri -like '*/index.json') { return @{versions=@($fixture.version)} }
    throw "Unexpected request $Uri"
}
function gh {
    $global:LASTEXITCODE=0
    $command = $args -join ' '
    switch -Wildcard ($command) {
        'api */git/ref/heads/*' { return $fixture.sha }
        'api */dotnetcore.yml/runs?*' {
            $build = @{id=10;run_attempt=1;head_branch=$fixture.branch;event='push';head_sha=$fixture.sha
                path='.github/workflows/dotnetcore.yml';status='completed';conclusion='success'}
            return ConvertTo-Json -InputObject @(@{workflow_runs=@($build)}) -Depth 6
        }
        'api */10/jobs?*' {
            $jobs = @('windows-latest','ubuntu-latest' | ForEach-Object { @{name="Build ($_)";status='completed';conclusion='success'} })
            return ConvertTo-Json -InputObject @(@{jobs=$jobs}) -Depth 6
        }
        'api */contents/scripts/release/registry-policy.json *' { return '{}' }
        'api */releases/tags/plugin-registry *' { return '{}' }
        'api --paginate *' { return $fixture.tag }
        'run download 300 --repo example/repo --name publication-receipt-1 --dir *' {
            New-Item -ItemType Directory -Force $args[-1] | Out-Null
            Copy-Item "$($fixture.folder)/verification/publication-submitted.json" -Destination $args[-1]
            return
        }
        'run download 300 --repo example/repo --name datasource-batch-1 --dir *' {
            Copy-Item "$($fixture.folder)/release/*" -Destination $args[-1] -Recurse
            return
        }
        'release view *' { throw 'Redundant GitHub metadata fetch.' }
        'release create *' {
            if ($fixture.published -or $env:BATCH_DRY_RUN -ne 'false' -or $args[2] -ne $fixture.tag -or
                $args[[array]::IndexOf($args,'--target')+1] -ne $fixture.sha) { throw 'Incorrect release create.' }
            $assets=foreach ($path in $args[-7..-1]) {
                Copy-Item -LiteralPath $path -Destination "$($fixture.folder)/remote/"
                @{name=Split-Path $path -Leaf;size=(Get-Item $path).Length;state='uploaded';digest="sha256:$(Get-ReleaseDigest $path)"}
            }
            $fixture.release=@{tag_name=$fixture.tag;prerelease=($args -contains '--prerelease');draft=$false;created_at="2026-01-01T00:00:00Z"
                createdAt='2026-01-01T00:00:00Z';assets=$assets}
            $fixture.published=$true
            return
        }
        'release download *' {
            $name=$args[[array]::IndexOf($args,'--pattern')+1]
            if ($name -match '\.(zip|s?nupkg)$') { throw 'Unexpected hosted binary download.' }
            $to=if ($args -contains '--output') { $args[[array]::IndexOf($args,'--output')+1] }
                elseif ($args -contains '--dir') { Join-Path $args[-1] $name } else { Join-Path $PWD $name }
            Copy-Item "$($fixture.folder)/remote/$name" $to -Force
            return
        }
        'release upload plugin-registry *' {
            Copy-Item $args[3] "$($fixture.folder)/remote/plugin-registry.json" -Force
            $fixture.updates++
            return
        }
        default { throw "Unexpected GitHub operation $command." }
    }
}
try {
    foreach ($key in $settings.Keys) {
        $previous[$key]=[Environment]::GetEnvironmentVariable($key)
        [Environment]::SetEnvironmentVariable($key,$settings[$key])
    }
    New-Item -ItemType Directory -Force "$root/remote" | Out-Null
    '{"schemaVersion":"1.2","plugins":[],"versionHistory":{},"withdrawals":[]}' | Set-Content "$root/remote/plugin-registry.json"
    $stage = "$PSScriptRoot/Invoke-BatchStage.ps1"
    & $stage -Stage Qualify -ArtifactRoot $root
    & $stage -Stage Prepare -ArtifactRoot $root
    if ($fixture.published -or $fixture.pushes -or $fixture.updates) { throw 'Dry run caused a write.' }
    $env:BATCH_DRY_RUN='false'
    & $stage -Stage Prepare -ArtifactRoot $root
    $env:BATCH_DIGEST = (Get-Content "$root/output" | Where-Object { $_ -like 'digest=*' } | Select-Object -Last 1).Substring(7)
    & $stage -Stage Publish -ArtifactRoot $root
    $result = Get-Content "$root/verification/publication-submitted.json" -Raw | ConvertFrom-Json -AsHashtable
    $expectedPushes=if ($catalog[0].PublishToNuGet) {2} else {0}
    if ($result.packages[$fixture.tag].status -ne 'Published' -or $fixture.pushes -ne $expectedPushes -or
        $fixture.updates -ne 1 -or !$result.registrySHA256) { throw 'Publication verification failed.' }
    if (!(Test-Path "$root/verification/publication-before.json") -or
        !(Test-Path "$root/verification/publication-registry.json") -or
        $result.bundleSHA256 -cne $env:BATCH_DIGEST -or !$result.priorRegistrySHA256) { throw 'Missing submission evidence.' }
    $env:GITHUB_RUN_ID='301'
    $env:BATCH_RESUME='300'
    & $stage -Stage Prepare -ArtifactRoot "$root/resume"
    if ((Get-Content "$root/output" -Tail 1) -ne 'requires_nuget=false') { throw 'Recovery requested an unnecessary credential.' }
    & $stage -Stage Publish -ArtifactRoot "$root/resume"
    $again = Get-Content "$root/resume/verification/publication-submitted.json" -Raw | ConvertFrom-Json -AsHashtable
    if ($again.batch -ne '301' -or $again.resumedFrom -ne '300' -or $again.packages[$fixture.tag].action -ne 'Existing' -or
        $fixture.pushes -ne $expectedPushes -or $fixture.updates -ne 2) { throw 'Repeat publication failed.' }
    Write-Host "Simulated batch passed for $Selection."
}
finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key,$previous[$key]) }
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}
