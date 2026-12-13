$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/common/DiagnosticArtifacts.ps1"
$tracked = git -C "$PSScriptRoot/.." -c core.quotePath=false ls-files -z
if ($LASTEXITCODE) { throw 'Unable to inspect the Git index.' }
Assert-NoDiagnosticArtifacts -Paths (($tracked -join "`n").Split([char]0, [StringSplitOptions]::RemoveEmptyEntries))
