# Requires a local Linux Docker engine. No host paths enter the capture container.
[CmdletBinding()]
param(
    [ValidateSet('Smoke','Full')][string]$Suite = 'Smoke',
    [ValidatePattern('^[A-Za-z]+$')][string]$Scenario,
    [switch]$IncludeHeapDumps,
    [switch]$Coverage
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/..").Path
& "$PSScriptRoot/Test-DiagnosticArtifacts.ps1"
$lab = Join-Path $root 'tools/dotnet-diagnostics'
$traces = @(Get-Content "$lab/cases.txt" | ForEach-Object { ($_ -split ' ')[0] })
$heaps = @(Get-Content "$lab/heaps.txt" | ForEach-Object { ($_ -split ' ')[0] })
$names = $traces + $heaps
if ($traces.Count -ne 10 -or $heaps.Count -ne 6 -or ($names | Sort-Object -Unique).Count -ne 16) {
    throw 'Incomplete or duplicate scenario catalog.'
}
if ($Scenario) {
    if ($Coverage) { throw "Coverage requires a suite run." }
    $selected = $names | Where-Object { $_ -eq $Scenario }
    if (!$selected) { throw "Choose a scenario from $($names -join ', ')." }
    $Scenario = $selected
    if ($Scenario -in $heaps -and !$IncludeHeapDumps) {
        throw 'Heap scenarios require explicit -IncludeHeapDumps.'
    }
}
$Suite = if ($Suite -eq 'Full') { 'Full' } else { 'Smoke' }
$endpoint = docker context inspect --format '{{.Endpoints.docker.Host}}'
if ($LASTEXITCODE -or $endpoint -notmatch '^(npipe|unix)://' -or $env:DOCKER_HOST -or $env:BUILDX_BUILDER) {
    throw 'Select a local Docker context and its default builder.'
}
if ((docker info --format '{{.OSType}}/{{.Architecture}}') -ne 'linux/x86_64') {
    throw 'A Linux x64 Docker engine is required.'
}
$image = docker build --builder (docker context show) --quiet -f "$root/tools/dotnet-diagnostics/Dockerfile" $root
if ($LASTEXITCODE -or $image -notmatch '^sha256:[a-f0-9]{64}$') { throw 'Diagnostic image build failed.' }
$name = "musoq-lab-$([guid]::NewGuid().ToString('N'))"
try {
    docker run --pull never --rm --name $name --hostname diagnostics --network none `
        --read-only --tmpfs /tmp:rw,exec,size=2048m --cpus 2 --memory 4g --memory-swap 4g `
        --cap-drop ALL --security-opt no-new-privileges --log-driver none --ulimit core=0 `
        $image $Suite $(if ($Scenario) { $Scenario } else { 'all' }) $(if ($IncludeHeapDumps) { 'heap' } else { 'trace' }) `
        $(if ($Coverage) { 'coverage' } else { 'standard' })
    if ($LASTEXITCODE) { throw 'Diagnostic suite failed.' }
} finally {
    if (docker ps -aq --filter "name=^/$name$") { docker rm -f $name | Out-Null }
}
