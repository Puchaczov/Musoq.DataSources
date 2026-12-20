function Get-MusoqRegistryPolicy {
    param([string]$Repository)

    # Read the default branch even when publishing from a historical release tag.
    $raw = gh api "repos/$Repository/contents/scripts/release/registry-policy.json" -H "Accept: application/vnd.github.raw+json"
    if ($LASTEXITCODE -ne 0 -or !$raw) {
        throw "Cannot read registry policy from the default branch of $Repository."
    }
    $entries = ($raw -join [Environment]::NewLine) | ConvertFrom-Json -AsHashtable -NoEnumerate
    if ($entries -isnot [System.Collections.IDictionary]) {
        throw "Registry policy must be an object keyed by package ID."
    }
    $policy = @{}
    foreach ($id in $entries.Keys) {
        $state = $entries[$id]
        if (!(Test-ValidPluginName -Name $id) -or $policy.ContainsKey($id) -or
            $state -isnot [System.Collections.IDictionary]) {
            throw "Invalid or duplicate registry policy identity."
        }
        foreach ($flag in $state.Keys) {
            if ($flag -cnotin @('experimental', 'withdrawn') -or $state[$flag] -isnot [bool]) {
                throw "Expected boolean experimental or withdrawn for $id."
            }
        }
        $policy[$id] = @{
            experimental = ($state['experimental'] -eq $true)
            withdrawn = ($state['withdrawn'] -eq $true)
        }
    }
    return $policy
}

function Set-MusoqRegistryPolicy {
    param([hashtable]$Registry, [hashtable]$Policy)

    # Package IDs are scoped to Registry.repository. Remove every casing from
    # history before deriving the public list, including for legacy readers.
    $Registry.withdrawals = @(
        foreach ($id in ($Policy.Keys | Sort-Object)) {
            if ($Policy[$id].withdrawn) {
                foreach ($name in @($Registry.versionHistory.Keys)) {
                    if ($name -eq $id) { $Registry.versionHistory.Remove($name) }
                }
                @{ name = $id }
            }
        }
    )
}
