[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'High')]
param(
    [switch]$KeepFiles
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RegistrySafety.ps1')

$expectedRoot = Get-JableNormalizedAbsolutePath -Path (Join-Path $env:LOCALAPPDATA 'Programs\JableDownload')
$installRoot = $expectedRoot
$registryPath = 'HKCU:\Software\Google\Chrome\NativeMessagingHosts\io.github.lindaoling.jable_download'
$nativeManifestPath = Join-Path $installRoot 'io.github.lindaoling.jable_download.json'
$registrySnapshot = Get-NativeHostRegistrySnapshot -RegistryPath $registryPath
if (
    $registrySnapshot.KeyExisted -and
    -not (Test-NativeHostRegistrationOwnership -Snapshot $registrySnapshot -ExpectedManifestPath $nativeManifestPath)
) {
    throw 'The Native Messaging Host registry key belongs to another installation; refusing to remove it.'
}

$installExists = Test-Path -LiteralPath $installRoot -PathType Container
if ((Test-Path -LiteralPath $installRoot) -and -not $installExists) {
    throw 'The expected installation path is not a directory.'
}
if ($installExists) {
    $resolvedRoot = (Resolve-Path -LiteralPath $installRoot).Path
    if (-not $resolvedRoot.Equals($expectedRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw 'Refusing to move an unexpected installation path.'
    }
}
if (-not $registrySnapshot.KeyExisted -and (-not $installExists -or $KeepFiles)) {
    Write-Output 'No managed Native Host registration requires removal.'
    return
}

$timestamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$suffix = [Guid]::NewGuid().ToString('N').Substring(0, 8)
$archiveRoot = "$expectedRoot.uninstalled-$timestamp-$suffix"
$registrationBackupName = "native-messaging-registration-$timestamp-$suffix.backup.json"
$recoveryDirectory = Join-Path $env:LOCALAPPDATA 'JableDownload\recovery'
$standaloneBackupPath = Join-Path $recoveryDirectory $registrationBackupName
$registrationBackupPath = if ($installExists) {
    Join-Path $installRoot $registrationBackupName
}
else {
    $standaloneBackupPath
}
$registrationRecord = [ordered]@{
    schemaVersion = 1
    capturedAtUtc = [DateTime]::UtcNow.ToString('o')
    registryPath = ConvertTo-NativeRegistryPath -RegistryPath $registryPath
    providerPath = $registryPath
    keyExisted = [bool]$registrySnapshot.KeyExisted
    defaultValueExisted = [bool]$registrySnapshot.DefaultValueExisted
    defaultValue = $registrySnapshot.DefaultValue
    defaultValueKind = $registrySnapshot.DefaultValueKind
    expectedManifestPath = $nativeManifestPath
} | ConvertTo-Json -Depth 4

$operationTarget = if ($installExists -and -not $KeepFiles) {
    "$registryPath and $installRoot"
}
else {
    $registryPath
}
$operation = if ($installExists -and -not $KeepFiles) {
    "Archive installed files at $archiveRoot, preserve registration metadata, and unregister the host"
}
else {
    "Preserve registration metadata and unregister the host"
}

if ($PSCmdlet.ShouldProcess($operationTarget, $operation)) {
    $currentRegistrySnapshot = Get-NativeHostRegistrySnapshot -RegistryPath $registryPath
    if (-not (Test-RegistrySnapshotsEqual -First $registrySnapshot -Second $currentRegistrySnapshot)) {
        throw 'The Native Messaging Host registry key changed during uninstall; refusing to continue.'
    }
    $registrationBackupDirectory = Split-Path -Parent $registrationBackupPath
    New-Item -ItemType Directory -Path $registrationBackupDirectory -Force | Out-Null

    [System.IO.File]::WriteAllText(
        $registrationBackupPath,
        $registrationRecord,
        [System.Text.UTF8Encoding]::new($false))

    $filesArchived = $false
    if ($installExists -and -not $KeepFiles) {
        Move-Item -LiteralPath $installRoot -Destination $archiveRoot
        $filesArchived = $true
    }

    try {
        $currentRegistrySnapshot = Get-NativeHostRegistrySnapshot -RegistryPath $registryPath
        if (-not (Test-RegistrySnapshotsEqual -First $registrySnapshot -Second $currentRegistrySnapshot)) {
            throw 'The Native Messaging Host registry key changed before removal; refusing to remove it.'
        }
        if ($registrySnapshot.KeyExisted) {
            Remove-Item -LiteralPath $registryPath
        }
    }
    catch {
        $removalError = $_.Exception
        $rollbackFailures = New-Object System.Collections.Generic.List[string]
        if ($filesArchived -and (Test-Path -LiteralPath $archiveRoot)) {
            try {
                Move-Item -LiteralPath $archiveRoot -Destination $installRoot
            }
            catch {
                $rollbackFailures.Add("installed files: $($_.Exception.Message)")
            }
        }

        if ($rollbackFailures.Count -gt 0) {
            $rollbackMessage = $rollbackFailures -join '; '
            throw "Uninstall failed: $($removalError.Message). Rollback also failed: $rollbackMessage"
        }
        throw $removalError
    }

    if ($filesArchived) {
        Write-Output "Installed files and registration backup were archived at: $archiveRoot"
    }
    elseif ($installExists) {
        Write-Output "Installed files were kept; registration backup: $registrationBackupPath"
    }
    else {
        Write-Output "Registration backup was saved at: $registrationBackupPath"
    }
    if ($registrySnapshot.KeyExisted) {
        Write-Output 'Removed the managed Native Messaging Host registration.'
    }
}
