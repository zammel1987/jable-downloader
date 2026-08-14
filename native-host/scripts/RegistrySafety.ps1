function Get-JableNormalizedAbsolutePath {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path
    )

    if ([string]::IsNullOrWhiteSpace($Path)) {
        throw 'Path must not be empty.'
    }

    $expandedPath = [Environment]::ExpandEnvironmentVariables($Path)
    $isDriveQualified = $expandedPath -match '^[A-Za-z]:[\\/]'
    $isUncQualified = $expandedPath -match '^[\\/]{2}[^\\/]+[\\/][^\\/]+(?:[\\/].*)?$'
    if (-not $isDriveQualified -and -not $isUncQualified) {
        throw "Path must be fully qualified: $Path"
    }

    return [System.IO.Path]::GetFullPath($expandedPath)
}

function Get-JableFileSha256 {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path
    )

    $sha256 = [System.Security.Cryptography.SHA256]::Create()
    $fileStream = $null
    try {
        $fileStream = [System.IO.File]::Open(
            $Path,
            [System.IO.FileMode]::Open,
            [System.IO.FileAccess]::Read,
            [System.IO.FileShare]::Read)
        $hashBytes = $sha256.ComputeHash($fileStream)
    }
    finally {
        if ($null -ne $fileStream) {
            $fileStream.Dispose()
        }
        $sha256.Dispose()
    }
    return ([System.BitConverter]::ToString($hashBytes)).Replace('-', '')
}

function Test-LowercaseExtensionId {
    param(
        [AllowNull()]
        [string]$ExtensionId
    )

    return $null -ne $ExtensionId -and $ExtensionId -cmatch '^[a-p]{32}$'
}

function Get-NativeHostRegistrySnapshot {
    param(
        [Parameter(Mandatory = $true)]
        [string]$RegistryPath
    )

    if (-not (Test-Path -LiteralPath $RegistryPath)) {
        return [pscustomobject]@{
            KeyExisted = $false
            DefaultValueExisted = $false
            DefaultValue = $null
            DefaultValueKind = $null
            AdditionalValueNames = @()
            SubKeyNames = @()
        }
    }

    $registryKey = Get-Item -LiteralPath $RegistryPath
    try {
        $valueNames = @($registryKey.GetValueNames())
        $defaultValueExisted = $valueNames -contains ''
        $additionalValueNames = @($valueNames | Where-Object { $_ -ne '' })
        $defaultValue = $null
        $defaultValueKind = $null
        if ($defaultValueExisted) {
            $defaultValue = $registryKey.GetValue(
                '',
                $null,
                [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
            $defaultValueKind = $registryKey.GetValueKind('').ToString()
        }

        return [pscustomobject]@{
            KeyExisted = $true
            DefaultValueExisted = $defaultValueExisted
            DefaultValue = $defaultValue
            DefaultValueKind = $defaultValueKind
            AdditionalValueNames = $additionalValueNames
            SubKeyNames = @($registryKey.GetSubKeyNames())
        }
    }
    finally {
        $registryKey.Close()
    }
}

function Get-RegistrySnapshotNames {
    param(
        [Parameter(Mandatory = $true)]
        $Snapshot,

        [Parameter(Mandatory = $true)]
        [string]$PropertyName
    )

    $property = $Snapshot.PSObject.Properties[$PropertyName]
    if ($null -eq $property) {
        return @()
    }
    return @($property.Value)
}

function Test-RegistrySnapshotNameSetsEqual {
    param(
        [AllowEmptyCollection()]
        [object[]]$FirstNames,

        [AllowEmptyCollection()]
        [object[]]$SecondNames
    )

    $firstList = @($FirstNames | ForEach-Object { [string]$_ } | Sort-Object)
    $secondList = @($SecondNames | ForEach-Object { [string]$_ } | Sort-Object)
    if ($firstList.Count -ne $secondList.Count) {
        return $false
    }
    for ($index = 0; $index -lt $firstList.Count; $index++) {
        if (-not $firstList[$index].Equals($secondList[$index], [System.StringComparison]::Ordinal)) {
            return $false
        }
    }
    return $true
}

function Test-RegistrySnapshotsEqual {
    param(
        [Parameter(Mandatory = $true)]
        $First,

        [Parameter(Mandatory = $true)]
        $Second
    )

    if ([bool]$First.KeyExisted -ne [bool]$Second.KeyExisted) {
        return $false
    }
    if (-not [bool]$First.KeyExisted) {
        return $true
    }
    if ([bool]$First.DefaultValueExisted -ne [bool]$Second.DefaultValueExisted) {
        return $false
    }
    if ([bool]$First.DefaultValueExisted) {
        if (-not [object]::Equals($First.DefaultValue, $Second.DefaultValue)) {
            return $false
        }
        if (-not [object]::Equals($First.DefaultValueKind, $Second.DefaultValueKind)) {
            return $false
        }
    }

    $firstValueNames = @(Get-RegistrySnapshotNames -Snapshot $First -PropertyName 'AdditionalValueNames')
    $secondValueNames = @(Get-RegistrySnapshotNames -Snapshot $Second -PropertyName 'AdditionalValueNames')
    $firstSubKeyNames = @(Get-RegistrySnapshotNames -Snapshot $First -PropertyName 'SubKeyNames')
    $secondSubKeyNames = @(Get-RegistrySnapshotNames -Snapshot $Second -PropertyName 'SubKeyNames')
    return (
        (Test-RegistrySnapshotNameSetsEqual -FirstNames $firstValueNames -SecondNames $secondValueNames) -and
        (Test-RegistrySnapshotNameSetsEqual -FirstNames $firstSubKeyNames -SecondNames $secondSubKeyNames)
    )
}

function Test-NativeHostRegistrationOwnership {
    param(
        [Parameter(Mandatory = $true)]
        $Snapshot,

        [Parameter(Mandatory = $true)]
        [string]$ExpectedManifestPath
    )

    if (-not $Snapshot.KeyExisted -or -not $Snapshot.DefaultValueExisted) {
        return $false
    }
    if (-not ($Snapshot.DefaultValue -is [string])) {
        return $false
    }

    $additionalValueNames = @(Get-RegistrySnapshotNames -Snapshot $Snapshot -PropertyName 'AdditionalValueNames')
    $subKeyNames = @(Get-RegistrySnapshotNames -Snapshot $Snapshot -PropertyName 'SubKeyNames')
    if ($additionalValueNames.Count -gt 0 -or $subKeyNames.Count -gt 0) {
        return $false
    }

    $valueKind = [string]$Snapshot.DefaultValueKind
    if (
        -not $valueKind.Equals('String', [System.StringComparison]::OrdinalIgnoreCase) -and
        -not $valueKind.Equals('ExpandString', [System.StringComparison]::OrdinalIgnoreCase)
    ) {
        return $false
    }

    try {
        $registeredPath = Get-JableNormalizedAbsolutePath -Path ([string]$Snapshot.DefaultValue)
        $expectedPath = Get-JableNormalizedAbsolutePath -Path $ExpectedManifestPath
    }
    catch {
        return $false
    }

    return $registeredPath.Equals($expectedPath, [System.StringComparison]::OrdinalIgnoreCase)
}

function Set-NativeHostRegistrationDefault {
    param(
        [Parameter(Mandatory = $true)]
        [string]$RegistryPath,

        [Parameter(Mandatory = $true)]
        [string]$ManifestPath
    )

    New-Item -Path $RegistryPath -Force | Out-Null
    Set-Item -LiteralPath $RegistryPath -Value $ManifestPath
}

function Open-JableWritableRegistryKey {
    param(
        [Parameter(Mandatory = $true)]
        [string]$RegistryPath
    )

    $nativePath = ConvertTo-NativeRegistryPath -RegistryPath $RegistryPath
    $currentUserPrefix = 'HKEY_CURRENT_USER\'
    $localMachinePrefix = 'HKEY_LOCAL_MACHINE\'

    if ($nativePath.StartsWith($currentUserPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
        $baseKey = [Microsoft.Win32.Registry]::CurrentUser
        $subKeyPath = $nativePath.Substring($currentUserPrefix.Length)
    }
    elseif ($nativePath.StartsWith($localMachinePrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
        $baseKey = [Microsoft.Win32.Registry]::LocalMachine
        $subKeyPath = $nativePath.Substring($localMachinePrefix.Length)
    }
    else {
        throw "Unsupported registry root: $RegistryPath"
    }

    $registryKey = $baseKey.OpenSubKey($subKeyPath, $true)
    if ($null -eq $registryKey) {
        throw "Registry key could not be opened for writing: $RegistryPath"
    }
    return $registryKey
}

function Restore-NativeHostRegistrySnapshot {
    param(
        [Parameter(Mandatory = $true)]
        [string]$RegistryPath,

        [Parameter(Mandatory = $true)]
        $Snapshot
    )

    if (-not $Snapshot.KeyExisted) {
        if (Test-Path -LiteralPath $RegistryPath) {
            Remove-Item -LiteralPath $RegistryPath
        }
        return
    }

    New-Item -Path $RegistryPath -Force | Out-Null
    $registryKey = Open-JableWritableRegistryKey -RegistryPath $RegistryPath
    try {
        if ($Snapshot.DefaultValueExisted) {
            $valueKind = [Microsoft.Win32.RegistryValueKind][System.Enum]::Parse(
                [Microsoft.Win32.RegistryValueKind],
                [string]$Snapshot.DefaultValueKind,
                $true)
            $registryKey.SetValue('', $Snapshot.DefaultValue, $valueKind)
        }
        elseif (@($registryKey.GetValueNames()) -contains '') {
            $registryKey.DeleteValue('', $false)
        }
    }
    finally {
        $registryKey.Close()
    }
}

function Get-LegacyCommandExecutablePath {
    param(
        [Parameter(Mandatory = $true)]
        [string]$CommandLine
    )

    if ([string]::IsNullOrWhiteSpace($CommandLine)) {
        throw 'The legacy protocol command is empty.'
    }

    $trimmedCommand = $CommandLine.Trim()
    if ($trimmedCommand[0] -eq '"') {
        $closingQuote = $trimmedCommand.IndexOf('"', 1)
        if ($closingQuote -lt 1) {
            throw 'The legacy protocol command has an unterminated executable path.'
        }
        if (
            $closingQuote + 1 -lt $trimmedCommand.Length -and
            -not [char]::IsWhiteSpace($trimmedCommand[$closingQuote + 1])
        ) {
            throw 'The legacy protocol command has invalid text after the executable path.'
        }
        $executablePath = $trimmedCommand.Substring(1, $closingQuote - 1)
    }
    else {
        $whitespace = [regex]::Match($trimmedCommand, '\s')
        $executablePath = if ($whitespace.Success) {
            $trimmedCommand.Substring(0, $whitespace.Index)
        }
        else {
            $trimmedCommand
        }
    }

    return Get-JableNormalizedAbsolutePath -Path $executablePath
}

function Test-LegacyExecutableOwnership {
    param(
        [Parameter(Mandatory = $true)]
        [string]$ExecutablePath,

        [Parameter(Mandatory = $true)]
        [string]$ProjectLegacyPath,

        [Parameter(Mandatory = $true)]
        [string]$TrustedSha256
    )

    try {
        $candidatePath = Get-JableNormalizedAbsolutePath -Path $ExecutablePath
        $expectedProjectPath = Get-JableNormalizedAbsolutePath -Path $ProjectLegacyPath
    }
    catch {
        return $false
    }

    $requiredFileName = 'N_m3u8DL-CLI_v3.0.2.exe'
    $candidateFileName = [System.IO.Path]::GetFileName($candidatePath)
    if (-not $candidateFileName.Equals($requiredFileName, [System.StringComparison]::OrdinalIgnoreCase)) {
        return $false
    }

    if ($candidatePath.Equals($expectedProjectPath, [System.StringComparison]::OrdinalIgnoreCase)) {
        return $true
    }

    if ($TrustedSha256 -notmatch '^[A-Fa-f0-9]{64}$') {
        return $false
    }
    if (-not (Test-Path -LiteralPath $candidatePath -PathType Leaf)) {
        return $false
    }

    try {
        $actualHash = Get-JableFileSha256 -Path $candidatePath
    }
    catch {
        return $false
    }
    return $actualHash.Equals($TrustedSha256, [System.StringComparison]::OrdinalIgnoreCase)
}

function ConvertTo-NativeRegistryPath {
    param(
        [Parameter(Mandatory = $true)]
        [string]$RegistryPath
    )

    $trimmedPath = $RegistryPath.Trim()
    $mappings = @(
        @('HKCU:\', 'HKEY_CURRENT_USER\'),
        @('HKLM:\', 'HKEY_LOCAL_MACHINE\'),
        @('HKEY_CURRENT_USER\', 'HKEY_CURRENT_USER\'),
        @('HKEY_LOCAL_MACHINE\', 'HKEY_LOCAL_MACHINE\')
    )
    foreach ($mapping in $mappings) {
        $sourcePrefix = $mapping[0]
        if ($trimmedPath.StartsWith($sourcePrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
            $suffix = $trimmedPath.Substring($sourcePrefix.Length)
            if ([string]::IsNullOrWhiteSpace($suffix)) {
                break
            }
            return $mapping[1] + $suffix
        }
    }

    throw "Unsupported registry path for reg.exe: $RegistryPath"
}

function Export-RegistryKeyBackup {
    param(
        [Parameter(Mandatory = $true)]
        [string]$NativeRegistryPath,

        [Parameter(Mandatory = $true)]
        [string]$BackupPath
    )

    $normalizedBackupPath = Get-JableNormalizedAbsolutePath -Path $BackupPath
    $backupDirectory = Split-Path -Parent $normalizedBackupPath
    New-Item -ItemType Directory -Path $backupDirectory -Force | Out-Null

    $regExecutable = Join-Path $env:SystemRoot 'System32\reg.exe'
    if (-not (Test-Path -LiteralPath $regExecutable -PathType Leaf)) {
        throw "reg.exe was not found at: $regExecutable"
    }

    $registryPathForExport = ConvertTo-NativeRegistryPath -RegistryPath $NativeRegistryPath
    & $regExecutable export $registryPathForExport $normalizedBackupPath /y | Out-Null
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $normalizedBackupPath -PathType Leaf)) {
        throw "Failed to export registry backup for $NativeRegistryPath"
    }

    return $normalizedBackupPath
}
