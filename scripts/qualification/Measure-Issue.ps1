[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Revision,
    [Parameter(Mandatory)][string]$Project,
    [Parameter(Mandatory)][string]$Filter,
    [Parameter(Mandatory)][string[]]$Fixture,
    [Parameter(Mandatory)][string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../..").Path
$out = (New-Item -ItemType Directory $OutputDirectory).FullName
$tree = git -C $root rev-parse --verify --end-of-options "$Revision^{tree}"
if ($LASTEXITCODE -or $tree -notmatch '^[a-f0-9]{40}$') { throw $Revision }
$folders = [Collections.Generic.HashSet[string]]::new()
function Add-Project([string]$name) {
    if (!$folders.Add($name)) { return }
    $xml = [xml](Get-Content "$root/$name/$name.csproj" -Raw)
    foreach ($ref in $xml.SelectNodes('//ProjectReference')) {
        Add-Project ([IO.Path]::GetFileNameWithoutExtension($ref.Include.Replace('\','/')))
    }
}
Add-Project $Project
$paths = @('Directory.Build.props','Directory.Build.targets','global.json','LICENSE','Shared','examples/native-plugin','MusoqPluginsDevelopment.md','MusoqAutonomousPluginDevelopment.md') + @($folders)
git -C $root archive --format=tar "--output=$out/source.tar" $tree -- @paths
if ($LASTEXITCODE) {throw 'Archive failed'}
tar -xf "$out/source.tar" -C $out
if ($LASTEXITCODE) {throw 'Extraction failed'}
$overlay = foreach ($path in @('Musoq.DataSources.Tests.Common/ProviderMeasurement.cs') + $Fixture) {
    if ($path -notmatch '^Musoq\.DataSources\.[\w.]*Tests(?:\.Common)?/[\w./-]+\.cs$' -or $path.Contains('..')) {
        throw "Expected a repository-relative test fixture path, got $path"
    }
    $target = Join-Path $out $path
    New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
    Copy-Item -LiteralPath "$root/$path" -Destination $target -Force
    [ordered]@{File=$path;Hash=(Get-FileHash $target).Hash}
}
[ordered]@{Revision=$Revision;Tree=$tree;Project=$Project;Filter=$Filter;Overlay=$overlay;Sdk=(dotnet --version)} |
    ConvertTo-Json -Depth 6 | Set-Content "$out/manifest.json"
dotnet build "$out/$Project" -c Release --nologo -v:q *> "$out/build.log"
if ($LASTEXITCODE) {throw "See $out/build.log"}
$previous = $env:MUSOQ_PROVIDER_SAMPLES
try {
    $env:MUSOQ_PROVIDER_SAMPLES = '1'
    dotnet test "$out/$Project" -c Release --no-build --filter $Filter --logger 'console;verbosity=detailed' *> "$out/test.log"
    if ($LASTEXITCODE) {throw "See $out/test.log"}
    $samples = @(Get-Content "$out/test.log" | Where-Object { $_ -match '^\s*sample,' } | ForEach-Object {$_.Trim()})
    if (!$samples.Count) { throw "No samples in $out/test.log" }
    $data = $samples | ConvertFrom-Csv -Header Kind,Name,Pass,Ticks,Bytes,Expected
    foreach ($group in $data | Group-Object Name) {
        if ($group.Count -ne 10) { throw "Incomplete samples for $($group.Name)" }
    }
    $data | Export-Csv "$out/samples.csv" -NoTypeInformation
} finally { $env:MUSOQ_PROVIDER_SAMPLES = $previous }
