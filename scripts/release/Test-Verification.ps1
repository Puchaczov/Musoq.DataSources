$ErrorActionPreference='Stop'
. "$PSScriptRoot/Verification.ps1"
function Expect-Failure($Operation, $Pattern) {
    try { & $Operation } catch { if ($_ -match $Pattern) { return }; throw }
    throw "Expected $Pattern."
}
$test=@{round=0;delays=0;github=0;reads=0;feed=@{};timeout=$false;corrupt=$false}
function Start-Sleep { $test.delays++ }
function gh { throw 'Local verifier must never dispatch.' }
function Invoke-RestMethod($Uri,$OutFile,[switch]$SkipHttpErrorCheck,$StatusCodeVariable,$TimeoutSec) {
    if ($OutFile) { throw 'Downloaded unindexed package.' }
    Set-Variable -Name $StatusCodeVariable -Value 404 -Scope 1
}
$r=@{tag='1.0.0-Musoq.DataSources.Sample';packageId='Musoq.DataSources.Sample';version='1.0.0';publishToNuGet=$true}
if ((Get-NuGetState $r . $null -IndexedOnly) -ne 'Indexing') { throw 'Unexpected index status.' }
$null=Invoke-VerificationRead { if (++$test.reads -le 3) {throw '503'} }
if ($test.delays -ne 3 -or $test.reads -ne 4) { throw 'Transient retry policy failed.' }
Expect-Failure { Invoke-VerificationRead { throw 'Corrupt payload' } } 'Corrupt payload'
if ($test.delays -ne 3) { throw 'Retried integrity error.' }

function Invoke-VerificationTasks($Tasks,$Repository,$Directory,$Registry,$Workers) {
    $test.round++
    foreach ($task in $Tasks) {
        $tag=$task.release.tag
        $result=@{tag=$tag;kind=$task.kind;state='Verified'}
        if ($task.kind -eq 'github') {
            $test.github++
            if ($test.corrupt) { $result.state='Failed'; $result.message='Wrong digest' }
        } else {
            if (!$test.feed.ContainsKey($tag)) { $test.feed[$tag]=0 }
            $test.feed[$tag]++
            if ($test.timeout -or $test.round -lt $task.release.visible) {
                $result.state='Indexing'
            } else {
                if ($task.cached) { $test.reused++ }
                else { Set-Content -LiteralPath "$Directory/$tag/nuget.payload" -Value $tag }
            }
        }
        $result
    }
}
$root=Join-Path ([IO.Path]::GetTempPath()) "release-verifier-$([guid]::NewGuid())"
$receipt=@{batch='50';repository='example/repo';sha='a'*40;registrySHA256='b'*64;packages=@{}}
$selection=@(foreach ($i in 1..4) {
    $tag="1.0.0-Musoq.DataSources.P$i"
    $receipt.packages[$tag]=@{status='Published'}
    @{tag=$tag;visible=@(3,1,2,1)[$i-1];publishToNuGet=$i -ne 4}
})
$bundle=@{items=@($selection | ForEach-Object { @{tag=$_.tag;manifestSha256='digest'} })}
try {
    $test.delays=0
    $test.timeout=$true
    Expect-Failure { Confirm-ReleasePackages $selection $receipt $bundle @{} $root 5 0 0 } 'Outstanding versions: .*P1.*P2.*P3'
    if (Test-Path "$root/publication-complete.json") { throw 'Timeout marked batch complete.' }
    $test.timeout=$false
    $test.corrupt=$true
    Expect-Failure { Confirm-ReleasePackages $selection $receipt $bundle @{} $root 5 60 0 } 'Wrong digest'
    $test.corrupt=$false
    $test.github=0
    $test.round=0
    $test.reused=0
    $test.feed.Clear()
    Confirm-ReleasePackages $selection $receipt $bundle @{} $root 5 60 0
    if ($test.github -ne 4 -or $test.feed.Count -ne 3 -or $test.delays -ne 2 -or
        $test.feed[$selection[0].tag] -ne 3 -or $test.feed[$selection[1].tag] -ne 1 -or
        $test.feed[$selection[2].tag] -ne 2 -or $test.reused -ne 2) { throw 'Unexpected polling or cache behavior.' }
    $result=Get-Content "$root/publication-complete.json" -Raw | ConvertFrom-Json -AsHashtable
    if ($result.packages.Values.Where({$_.status -eq 'Verified'}).Count -ne 4) { throw 'Incomplete verification.' }
} finally {
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}
Write-Host 'Local verification tests passed.'
