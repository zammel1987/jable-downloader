[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'High')]
param(
    [ValidateSet('CurrentUser', 'LocalMachine')]
    [string]$Scope = 'CurrentUser'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RegistrySafety.ps1')

$trustedLegacySha256 = 'B9E50E69E722B427D8BCAFD1ECAA355D3AE79D9DAE6B5FD87095FDB01BEF8195'
$hostRoot = Split-Path -Parent $PSScriptRoot
$projectRoot = Split-Path -Parent $hostRoot
$projectLegacyPath = Join-Path $projectRoot 'N_m3u8DL-CLI_v3.0.2.exe'
$root = if ($Scope -eq 'LocalMachine') { 'HKLM:' } else { 'HKCU:' }
$protocolPath = Join-Path $root 'Software\Classes\m3u8dl'
$commandPath = Join-Path $protocolPath 'shell\open\command'
if (-not (Test-Path -LiteralPath $protocolPath)) {
    Write-Output "No legacy m3u8dl registration exists in $Scope."
    return
}

$commandSnapshot = Get-NativeHostRegistrySnapshot -RegistryPath $commandPath
$command = if ($commandSnapshot.KeyExisted -and $commandSnapshot.DefaultValueExisted) {
    $commandSnapshot.DefaultValue
}
else {
    $null
}
if (-not ($command -is [string])) {
    throw 'The protocol command is missing or is not a string; refusing to remove it.'
}

try {
    $legacyExecutablePath = Get-LegacyCommandExecutablePath -CommandLine $command
}
catch {
    throw "The protocol command cannot be parsed safely; refusing to remove it. $($_.Exception.Message)"
}
$ownershipParameters = @{
    ExecutablePath = $legacyExecutablePath
    ProjectLegacyPath = $projectLegacyPath
    TrustedSha256 = $trustedLegacySha256
}
if (-not (Test-LegacyExecutableOwnership @ownershipParameters)) {
    throw 'The protocol command does not point to the exact trusted legacy executable; refusing to remove it.'
}

$timestamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$suffix = [Guid]::NewGuid().ToString('N').Substring(0, 8)
$backupDirectory = Join-Path $env:LOCALAPPDATA 'JableDownload\registry-backups'
$backupPath = Join-Path $backupDirectory "m3u8dl-$Scope-$timestamp-$suffix.reg"
$operation = "Export the registry key to $backupPath, then remove the exact legacy m3u8dl registration"
if ($PSCmdlet.ShouldProcess($protocolPath, $operation)) {
    $currentCommandSnapshot = Get-NativeHostRegistrySnapshot -RegistryPath $commandPath
    if (-not (Test-RegistrySnapshotsEqual -First $commandSnapshot -Second $currentCommandSnapshot)) {
        throw 'The legacy protocol command changed before backup; refusing to continue.'
    }

    $exportedBackupPath = Export-RegistryKeyBackup -NativeRegistryPath $protocolPath -BackupPath $backupPath
    $currentCommandSnapshot = Get-NativeHostRegistrySnapshot -RegistryPath $commandPath
    if (-not (Test-RegistrySnapshotsEqual -First $commandSnapshot -Second $currentCommandSnapshot)) {
        throw "The legacy protocol command changed after backup; refusing to remove it. Backup retained at: $exportedBackupPath"
    }

    Remove-Item -LiteralPath $protocolPath -Recurse
    Write-Output "Registry backup saved at: $exportedBackupPath"
    Write-Output "Removed the legacy m3u8dl registration from $Scope."
}
