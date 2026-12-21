. "$PSScriptRoot/Publication.ps1"
. "$PSScriptRoot/Qualification.ps1"

function Invoke-VerificationRead([scriptblock]$Read) {
    for ($retry=0; ; $retry++) {
        try { return & $Read }
        catch {
            if ($retry -ge 3 -or ($_.Exception -isnot [Net.Http.HttpRequestException] -and
                $_.Exception -isnot [TimeoutException] -and $_.Exception -isnot [OperationCanceledException] -and
                $_ -notmatch 'Cannot (query|download)|\b(408|429|5\d\d)\b')) { throw }
            Start-Sleep -Seconds ([math]::Pow(2,$retry))
        }
    }
}

function Assert-RegistryHistory($Before, $After) {
    foreach ($id in $Before.versionHistory.Keys) {
        if (@($After['withdrawals'] | Where-Object { $_ -and $_.name -ceq $id }).Count) { continue }
        foreach ($version in $Before.versionHistory[$id].Keys) {
            $old = $Before.versionHistory[$id][$version]
            $new = $After.versionHistory[$id][$version]
            if (!$new -or $old.releaseTag -cne $new.releaseTag -or
                ($old['runtimeCompatibility'] -and !(Test-MusoqCompatibilityEqual $old.runtimeCompatibility $new.runtimeCompatibility))) {
                throw "Registry history changed for $id $version."
            }
            if ($old['artifacts']) {
                foreach ($rid in $script:MusoqRequiredArtifactPlatforms) {
                    foreach ($key in 'fileName','md5','sha256','sizeBytes') {
                        if ($old.artifacts[$rid][$key] -cne $new.artifacts[$rid][$key]) {
                            throw "Registry history changed for $id $version $rid."
                        }
                    }
                }
            }
        }
    }
}

function Test-PublishedGitHubPackage($Task, $Repository, $Directory, $Registry) {
    $release = $Task.release
    $state = Invoke-VerificationRead { Read-GitHubRelease $Repository $release $Directory $Task.original }
    if (!$state.complete -or $state.target -cne $Task.record.target -or $state.assets.Count -ne $Task.record.assets.Count) {
        throw "Unexpected target or incomplete release for $($release.tag)."
    }
    foreach ($name in $state.assets.Keys) {
        if ($state.assets[$name] -cne $Task.record.assets[$name]) { throw "Receipt conflict for $name." }
    }
    foreach ($rid in $script:MusoqRequiredArtifactPlatforms) {
        $path = Join-Path $state.directory $state.metadata.artifacts.$rid.fileName
        $embedded = Get-MusoqPluginPackageCompatibility -PackagePath $path
        if (!(Test-MusoqCompatibilityEqual $embedded $state.metadata.runtimeCompatibility)) {
            throw "Embedded compatibility mismatch for $path."
        }
    }
    Assert-RegisteredRelease $Registry $release $state
    return 'Verified'
}

function Test-PublishedNuGetPackage($Task, $Directory) {
    $r = $Task.release
    $dir = Join-Path $Directory $r.tag
    $name = "$($r.packageId).$($r.version).nupkg"
    $expected = if ($Task.original) { Join-Path $Task.original "nupkgs/$name" } else { Join-Path $dir $name }
    $payload = Join-Path $dir 'nuget.payload'
    if ($Task.cached -and (Test-Path -LiteralPath $payload) -and (Get-ReleaseDigest $payload) -ceq $Task.cached) {
        if ((Get-PackagePayload $payload $r) -cne (Get-PackagePayload $expected $r)) { throw "Cached payload conflict for $name." }
        return 'Verified'
    }
    return Invoke-VerificationRead { Get-NuGetState $r $dir $expected -IndexedOnly }
}

function Invoke-VerificationTasks($Tasks, $Repository, $Directory, $Registry, $Workers) {
    $scriptFile = $PSCommandPath
    $Tasks | ForEach-Object -Parallel {
        $task = $_
        try {
            . $using:scriptFile
            $state = if ($task.kind -eq 'github') {
                Test-PublishedGitHubPackage $task $using:Repository $using:Directory $using:Registry
            } else {
                Test-PublishedNuGetPackage $task $using:Directory
            }
            @{tag=$task.release.tag;kind=$task.kind;state=$state}
        } catch { @{tag=$task.release.tag;kind=$task.kind;state='Failed';message="$($_.Exception.Message) $($_.ScriptStackTrace)"} }
    } -ThrottleLimit $Workers
}

function Confirm-ReleasePackages($Selection, $Receipt, $Bundle, $Registry, $Folder, $Workers, $TimeoutSeconds, $PollSeconds) {
    $progressPath = Join-Path $Folder 'verification-progress.json'
    $verified = Join-Path $Folder 'verified'
    $prior = @{}
    if (Test-Path $progressPath) {
        $saved = Get-Content $progressPath -Raw | ConvertFrom-Json -AsHashtable
        if ($saved.batch -eq $Receipt.batch -and $saved.sha -ceq $Receipt.sha -and
            $saved.registrySHA256 -ceq $Receipt.registrySHA256) { $prior = $saved.packages }
    }
    $progress = @{batch=$Receipt.batch;sha=$Receipt.sha;registrySHA256=$Receipt.registrySHA256;packages=@{}}
    $todo = @()
    $feeds = @{}
    foreach ($r in $Selection) {
        $tag = $r.tag
        New-Item -ItemType Directory -Force (Join-Path $verified $tag) | Out-Null
        $original = if (@($Bundle.items | Where-Object { $_.tag -ceq $tag -and $_.manifestSha256 }).Count) {
            Join-Path $Folder "original/$tag"
        }
        $record = $Receipt.packages[$tag]
        $progress.packages[$tag] = @{github='Pending';nuget='Disabled'}
        $task = @{kind='github';release=$r;record=$record;original=$original}
        $todo += $task
        if ($r.publishToNuGet) {
            $progress.packages[$tag].nuget = 'Indexing'
            $feed = $task.Clone()
            $feed.kind='nuget'
            $feed.cached=if ($prior[$tag]) { $prior[$tag]['nugetSHA256'] }
            $feeds[$tag]=$feed
        }
    }
    $until = [DateTimeOffset]::UtcNow.AddSeconds($TimeoutSeconds)
    do {
        $pending = @($Selection | Where-Object { $progress.packages[$_.tag].nuget -eq 'Indexing' })
        foreach ($r in $pending) {
            $entry = $progress.packages[$r.tag]
            if ($feeds[$r.tag].original -or $entry.github -eq 'Verified') { $todo += $feeds[$r.tag] }
        }
        $errors = @()
        # Submit feed checks first so a slow GitHub download never holds a NuGet worker in a sleep loop.
        $ordered = @($todo | Sort-Object kind -Descending)
        Invoke-VerificationTasks $ordered $Receipt.repository $verified $Registry $Workers | ForEach-Object {
            $result = $_
            $entry = $progress.packages[$result.tag]
            $entry[$result.kind]=$result.state
            if ($result.state -eq 'Failed') { $entry.error=$result.message; $errors += "$($result.tag) $($result.message)" }
            if ($result.kind -eq 'nuget' -and $result.state -eq 'Verified') {
                $entry.nugetSHA256 = Get-ReleaseDigest "$verified/$($result.tag)/nuget.payload"
            }
            if ($result.state -eq 'Verified') { Write-Host "$($result.kind) verified $($result.tag)" }
            Save-ReleaseJson $progressPath $progress
        }
        if ($errors.Count) { throw ($errors -join [Environment]::NewLine) }
        $pending = @($Selection | Where-Object { $progress.packages[$_.tag].nuget -eq 'Indexing' })
        $done = @($progress.packages.Values | Where-Object github -eq 'Verified').Count
        $total = @($Selection | Where-Object publishToNuGet).Count
        Write-Host "GitHub and registry $done/$($Selection.Count), assets $($done*7)/$($Selection.Count*7), NuGet $($total-$pending.Count)/$total"
        if ($done -ne $Selection.Count) { throw 'Incomplete GitHub verification.' }
        if (!$pending.Count) { break }
        $names = $pending.tag -join ', '
        $remaining = ($until - [DateTimeOffset]::UtcNow).TotalSeconds
        if ($remaining -le 0) { throw "Indexing deadline reached. Outstanding versions: $names" }
        Write-Host "Waiting locally for $names"
        $todo = @()
        Start-Sleep -Seconds ([Math]::Min([double]$PollSeconds,$remaining))
    } while ($true)
    foreach ($r in $Selection) {
        $entry=$progress.packages[$r.tag]
        if ($r.publishToNuGet -and $entry.nuget -ne 'Verified') { throw "Unverified $($r.tag)." }
        $record=$Receipt.packages[$r.tag]
        $record.status='Verified'
        $record.nuget=$entry.nuget
        if ($r.publishToNuGet) { $record.nugetSHA256=$entry.nugetSHA256 }
    }
    Save-ReleaseJson $progressPath $progress
    $Receipt.verifiedAtUtc=[datetime]::UtcNow.ToString('o')
    Save-ReleaseJson "$Folder/publication-complete.json" $Receipt
}
