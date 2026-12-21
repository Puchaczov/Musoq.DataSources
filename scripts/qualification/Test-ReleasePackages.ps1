[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $PackageDirectory,
    [Parameter(Mandatory)][string] $EvidenceDirectory
)

. "$PSScriptRoot/../release/Release.Common.ps1"
. "$PSScriptRoot/../common/Plugin-Compatibility.ps1"

$source = (Resolve-Path -LiteralPath $PackageDirectory).Path
$out = (New-Item -ItemType Directory -Path $EvidenceDirectory).FullName
$feed = (New-Item -ItemType Directory -Path "$out/feed").FullName
$consumer = (New-Item -ItemType Directory -Path "$out/consumer").FullName
$cache = (dotnet nuget locals global-packages --list) -replace '^[^:]+:\s*',''
$commit = Get-CandidateSha
$core = ([xml](Get-Content "$(Get-ReleaseRepositoryRoot)/Directory.Build.props" -Raw)).SelectSingleNode('//MusoqTypedCoreVersion').InnerText
$assemblies = @{}
$packages = @(Get-ReleasePackages)
$references = foreach ($package in $packages) {
    $id = $package.PackageId
    $version = $package.Version
    $file = "$id.$version.nupkg"
    $paths = @(Get-ChildItem -LiteralPath $source -Recurse -File -Filter $file)
    if ($paths.Count -ne 1) { throw "Expected one copy of $file" }
    Copy-Item -LiteralPath $paths[0].FullName -Destination $feed
    $archive = [IO.Compression.ZipFile]::OpenRead("$feed/$file")
    try {
        $reader = [IO.StreamReader]::new($archive.GetEntry("$id.nuspec").Open())
        try { $spec = [xml]$reader.ReadToEnd() } finally { $reader.Dispose() }
        $meta = $spec.package.metadata
        if ($meta.id -cne $id -or $meta.version -ne $version -or $meta.repository.commit -ne $commit) {
            throw "Release identity mismatch in $file"
        }

        $deps = @($spec.SelectNodes("//*[local-name()='dependency']") | Where-Object id -Like 'Musoq.*')
        if ($deps.Count -ne 2 -or $deps.id -notcontains 'Musoq.Schema' -or $deps.id -notcontains 'Musoq.Plugins' -or
            @($deps | Where-Object version -NE $core).Count) { throw "Unexpected Musoq dependencies in $file" }
        $names = @()
        foreach ($entry in $archive.Entries | Where-Object FullName -Like '*.dll') {
            $name = $entry.Name
            if ($entry.FullName -ne "lib/net10.0/$name" -or
                $name -notin @("$id.dll",'Musoq.DataSources.AsyncRowsSource.dll','Musoq.DataSources.LLMHelpers.dll')) {
                throw "Unexpected assembly in $file ($name)"
            }
            $stream = $entry.Open()
            try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
            finally { $stream.Dispose() }
            if ($assemblies.ContainsKey($name) -and $assemblies[$name] -ne $hash) { throw "Different copies of $name" }
            $assemblies[$name] = $hash
            $names += $name
        }
        if ($names -notcontains "$id.dll") { throw "Missing $id.dll" }
        $package | Add-Member -NotePropertyName Bundled -NotePropertyValue $names
    } finally { $archive.Dispose() }
    "<PackageReference Include=`"$id`" Version=`"[$version]`" />"
}

# Keep the release packages out of the user's global package cache, including on a version collision.
Copy-Item "$PSScriptRoot/TypedDataSourcesConsumer/Program.cs" $consumer
'<Project />' | Set-Content "$consumer/Directory.Build.props"
'<Project />' | Set-Content "$consumer/Directory.Build.targets"
@"
<configuration>
 <packageSources><clear />
  <add key="release" value="$([Security.SecurityElement]::Escape($feed))" />
  <add key="cache" value="$([Security.SecurityElement]::Escape($cache))" />
 </packageSources>
 <packageSourceMapping><clear />
  <packageSource key="release"><package pattern="Musoq.DataSources.*" /></packageSource>
  <packageSource key="cache"><package pattern="*" /></packageSource>
 </packageSourceMapping>
</configuration>
"@ | Set-Content "$consumer/NuGet.Config"
@"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Musoq.Converter" Version="[$core]" />
    $($references -join [Environment]::NewLine)
  </ItemGroup>
</Project>
"@ | Set-Content "$consumer/Consumer.csproj"

dotnet restore $consumer --packages "$out/packages" --configfile "$consumer/NuGet.Config" -v:q *> "$out/restore.log"
if ($LASTEXITCODE) { throw "Consumer restore failed. See $out/restore.log" }
dotnet build $consumer -c Release --no-restore -v:q *> "$out/build.log"
if ($LASTEXITCODE) { throw "Consumer build failed. See $out/build.log" }
$binary = "$consumer/bin/Release/net10.0"
$assets = Get-Content "$consumer/obj/project.assets.json" -Raw | ConvertFrom-Json -AsHashtable -Depth 100
foreach ($id in 'Musoq.Converter','Musoq.Evaluator','Musoq.Abstractions','Musoq.Parser','Musoq.Schema','Musoq.Plugins') {
    if (!$assets.libraries.Contains("$id/$core")) { throw "Unexpected resolved version of $id" }
}
foreach ($name in $assemblies.Keys) {
    if ((Get-FileHash "$binary/$name").Hash -ne $assemblies[$name]) { throw "Consumer assembly mismatch for $name" }
}
foreach ($package in $packages) {
    $entry = "$binary/$($package.PackageId).dll"
    Assert-MusoqPluginDirectAssemblyReferences $entry
    foreach ($ref in Get-MusoqAssemblyReferenceNames $entry) {
        if ($ref -like 'Musoq.DataSources.*' -and $package.Bundled -notcontains "$ref.dll") {
            throw "$entry requires a missing private helper $ref"
        }
    }
}

dotnet "$binary/Consumer.dll" "$out/fixtures" *> "$out/execution.log"
if ($LASTEXITCODE -or !(Select-String -LiteralPath "$out/execution.log" -SimpleMatch -Pattern 'TYPED_DATASOURCES_CONSUMER_OK')) {
    throw "Consumer execution failed. See $out/execution.log"
}
[ordered]@{
    Commit=$commit; Core=$core; Providers=$packages.Count; Assemblies=$assemblies; SqlContracts=3
} | ConvertTo-Json -Depth 5 | Set-Content "$out/qualification.json"
Write-Output "$out/qualification.json"
