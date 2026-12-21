$ErrorActionPreference='Stop'
. "$PSScriptRoot/Release.Common.ps1"
. "$PSScriptRoot/Qualification.ps1"
function Expect-Blocked($Check, $Pattern) {
    try { & $Check } catch { if ($_ -match $Pattern) { return }; throw }
    throw "Expected rejection for $Pattern."
}
$fixture=@{downloads=0;sha=Get-CandidateSha; branch='release/18.0.0-alpha.1'; tips=0; sent=0; moved=$false}
$fixture.run=@{head_repository=@{full_name='example/repo'};repository=@{full_name='example/repo'}
    id=19;path='.github/workflows/release-datasources-batch.yml';head_branch=$fixture.branch
    event='workflow_dispatch';head_sha=$fixture.sha;status='completed';conclusion='success';run_attempt=1}
function gh {
    $global:LASTEXITCODE = 0
    $command = $args -join ' '
    switch -Wildcard ($command) {
        'api */git/ref/heads/*' {
            $fixture.tips++
            if ($fixture.moved -and $fixture.tips -gt 1) { return 'b'*40 }
            return $fixture.sha
        }
        'api */dotnetcore.yml/runs?*' {
            if ($command -notmatch [regex]::Escape([Uri]::EscapeDataString($fixture.branch)) -and
                $command -notmatch [regex]::Escape($fixture.branch)) { throw "No build fixture for $command" }
            $build = @{id=10;run_attempt=1;head_branch=$fixture.branch;event='push';head_sha=$fixture.sha
                path='.github/workflows/dotnetcore.yml';status='completed';conclusion='success'}
            return ConvertTo-Json -InputObject @(@{workflow_runs=@($build)}) -Depth 6
        }
        'api */10/jobs?*' {
            $jobs = @('windows-latest','ubuntu-latest' | ForEach-Object { @{name="Build ($_)";status='completed';conclusion='success'} })
            return ConvertTo-Json -InputObject @(@{jobs=$jobs}) -Depth 6
        }
        'api -X POST */dispatches --input -' {
            $fixture.sent++
            $fixture.request = $input | ConvertFrom-Json
            return '{"workflow_run_id":19}'
        }
        'api repos/example/repo/actions/runs/19' { return $fixture.run | ConvertTo-Json -Depth 6 }
        'run download 19 --repo example/repo --name publication-receipt-1 --dir *' {
            $fixture.downloads++
            $global:LASTEXITCODE = 1
            return
        }
        default { throw "Unexpected GitHub operation $command." }
    }
}
$helper = "$PSScriptRoot/Invoke-ReleaseBatch.ps1"
$tmp=Join-Path ([IO.Path]::GetTempPath()) "release-helper-$([guid]::NewGuid())"
$parameters = @{OutputRoot=$tmp;Branch=$fixture.branch;Repository='example/repo';Selection='json'}
Expect-Blocked { Assert-DispatchIdentity $fixture.sha '' $fixture.branch branch $fixture.sha $false } 'expected_sha'
Expect-Blocked { Assert-DispatchIdentity $fixture.sha $fixture.sha $fixture.branch tag $fixture.sha $false } 'expected_sha'
Expect-Blocked { Assert-BatchRun $fixture.run 'example/repo' ('b'*40) $fixture.branch } 'does not match'
Expect-Blocked { & $helper @parameters -ExpectedSha ('b'*40) -Publish } 'expected_sha'
Expect-Blocked { & $helper -Repository example/repo -Branch feature/test -Selection json -Publish } 'ineligible'
$fixture.tips=0
$fixture.moved=$true
Expect-Blocked { & $helper @parameters -Publish } 'no longer points'
if ($fixture.sent) { throw 'Dispatched despite branch movement.' }
$fixture.moved=$false
& $helper @parameters
if ($fixture.sent -ne 1 -or !$fixture.request.inputs.dry_run -or $fixture.request.inputs.expected_sha -cne $fixture.sha) {
    throw 'The helper failed to dispatch an exact dry run.'
}
$fixture.run.conclusion='failure'
Expect-Blocked { & $helper @parameters -Publish -ResumeRunId 15 } 'concluded failure'
if ($fixture.sent -ne 2 -or $fixture.request.inputs.dry_run -or $fixture.request.inputs.resume_run_id -ne '15') {
    throw 'The helper failed to dispatch an explicit recovery.'
}
if ($fixture.downloads -ne 1) { throw 'Expected only a failed run recovery request.' }
$fixture.run.conclusion='success'
try {
    Expect-Blocked { & $helper @parameters -Publish } 'Cannot download submission receipt'
    if ($fixture.sent -ne 3 -or $fixture.downloads -ne 5) { throw 'Verifier did not retry locally or caused another dispatch.' }
} finally {
    if (Test-Path "$tmp/19") { [IO.Directory]::Delete("$tmp/19") }
    if (Test-Path $tmp) { [IO.Directory]::Delete($tmp) }
}
$subset=@(& "$PSScriptRoot/Resolve-BatchRelease.ps1" -Selection 'json,git,json' -Json | ConvertFrom-Json)
if (($subset.slug -join ',') -cne 'git,json') { throw 'Expected manifest order with duplicate removal.' }
Write-Host 'Dispatch tests passed.'
