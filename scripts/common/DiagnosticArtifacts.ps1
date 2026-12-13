function Assert-NoDiagnosticArtifacts {
    param([Parameter(Mandatory)][string[]]$Paths)
    foreach ($item in $Paths) {
        if ($item -match '(?:^|[/\\])core(?:\.\d+)?$|\.(?:nettrace|etlx|dmp|dump|gcdump|core|midx(?:-.*)?)(?:\.(?:zip|gz|zst))?$') {
            throw 'Diagnostic captures and derived indexes must remain outside Git and packages.'
        }
    }
}
