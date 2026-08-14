Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$projectRoot = Split-Path -Parent $PSScriptRoot
$scriptRoots = @(
    $PSScriptRoot,
    (Join-Path $projectRoot 'native-host\scripts')
)
$scriptFiles = @(
    Get-ChildItem -LiteralPath $scriptRoots -Filter '*.ps1' -File |
        Sort-Object -Property FullName -Unique
    Get-Item -LiteralPath (Join-Path $projectRoot 'install.ps1')
)
$scriptFiles = @($scriptFiles | Sort-Object -Property FullName -Unique)
$failures = New-Object System.Collections.Generic.List[string]

foreach ($scriptFile in $scriptFiles) {
    $tokens = $null
    $parseErrors = $null
    [System.Management.Automation.Language.Parser]::ParseFile(
        $scriptFile.FullName,
        [ref]$tokens,
        [ref]$parseErrors) | Out-Null

    foreach ($parseError in $parseErrors) {
        $relativePath = $scriptFile.FullName.Substring($projectRoot.Length + 1)
        $line = $parseError.Extent.StartLineNumber
        $column = $parseError.Extent.StartColumnNumber
        $failures.Add("${relativePath}:${line}:${column} $($parseError.Message)")
    }
}

if ($failures.Count -gt 0) {
    throw "PowerShell syntax check failed:`n$($failures -join [Environment]::NewLine)"
}

$scriptLabel = if ($scriptFiles.Count -eq 1) { 'script' } else { 'scripts' }
Write-Output "PowerShell syntax check passed: $($scriptFiles.Count) $scriptLabel."
