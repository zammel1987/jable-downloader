Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$projectRoot = Split-Path -Parent $PSScriptRoot
$safetyScript = Join-Path $projectRoot 'native-host\scripts\RegistrySafety.ps1'
if (-not (Test-Path -LiteralPath $safetyScript -PathType Leaf)) {
    throw "PowerShell safety helpers are missing: $safetyScript"
}
. $safetyScript

$script:assertionCount = 0

function Assert-True {
    param(
        [bool]$Condition,
        [string]$Message
    )

    if (-not $Condition) {
        throw "Assertion failed: $Message"
    }
    $script:assertionCount++
}

function Assert-False {
    param(
        [bool]$Condition,
        [string]$Message
    )

    Assert-True (-not $Condition) $Message
}

function Assert-Equal {
    param(
        [AllowNull()]
        $Expected,
        [AllowNull()]
        $Actual,
        [string]$Message
    )

    if (-not [object]::Equals($Expected, $Actual)) {
        throw "Assertion failed: $Message. Expected '$Expected', got '$Actual'."
    }
    $script:assertionCount++
}

function Assert-Throws {
    param(
        [scriptblock]$Action,
        [string]$Message
    )

    try {
        & $Action | Out-Null
    }
    catch {
        $script:assertionCount++
        return
    }
    throw "Assertion failed: $Message"
}

$lowercaseExtensionId = 'abcdefghijklmnopabcdefghijklmnop'
$uppercaseExtensionId = 'Abcdefghijklmnopabcdefghijklmnop'
Assert-True (Test-LowercaseExtensionId -ExtensionId $lowercaseExtensionId) 'lowercase extension IDs should be accepted'
Assert-False (Test-LowercaseExtensionId -ExtensionId $uppercaseExtensionId) 'uppercase extension IDs should be rejected'
Assert-False (Test-LowercaseExtensionId -ExtensionId 'abcdefghijklmnop') 'short extension IDs should be rejected'

$legacyName = 'N_m3u8DL-CLI_v3.0.2.exe'
$quotedCommand = '"C:\Program Files\Jable Download\N_m3u8DL-CLI_v3.0.2.exe" "%1"'
$quotedPath = Get-LegacyCommandExecutablePath -CommandLine $quotedCommand
Assert-Equal 'C:\Program Files\Jable Download\N_m3u8DL-CLI_v3.0.2.exe' $quotedPath 'quoted executable paths should be parsed exactly'

$unquotedCommand = 'C:\JableDownload\N_m3u8DL-CLI_v3.0.2.exe "%1"'
$unquotedPath = Get-LegacyCommandExecutablePath -CommandLine $unquotedCommand
Assert-Equal 'C:\JableDownload\N_m3u8DL-CLI_v3.0.2.exe' $unquotedPath 'unquoted executable paths without spaces should be parsed'
Assert-Throws { Get-LegacyCommandExecutablePath -CommandLine '"C:\broken.exe %1' } 'unterminated quoted executable paths should be rejected'
Assert-Throws { Get-LegacyCommandExecutablePath -CommandLine 'relative\N_m3u8DL-CLI_v3.0.2.exe "%1"' } 'relative executable paths should be rejected'
Assert-Throws { Get-JableNormalizedAbsolutePath -Path 'C:relative\file.exe' } 'drive-relative paths should be rejected'
Assert-Throws { Get-JableNormalizedAbsolutePath -Path '\relative\file.exe' } 'current-drive rooted paths should be rejected'

$projectLegacyPath = Join-Path $projectRoot $legacyName
Assert-True (
    Test-LegacyExecutableOwnership `
        -ExecutablePath $projectLegacyPath `
        -ProjectLegacyPath $projectLegacyPath `
        -TrustedSha256 ('0' * 64)
) 'the exact legacy project path should be recognized even when the file is absent'
Assert-False (
    Test-LegacyExecutableOwnership `
        -ExecutablePath (Join-Path $projectRoot 'N_m3u8DL-CLI-other.exe') `
        -ProjectLegacyPath $projectLegacyPath `
        -TrustedSha256 ('0' * 64)
) 'renamed legacy executables should be rejected'

$temporaryDirectory = Join-Path ([System.IO.Path]::GetTempPath()) "jable-powershell-test-$([Guid]::NewGuid().ToString('N'))"
$temporaryExecutable = Join-Path $temporaryDirectory $legacyName
try {
    New-Item -ItemType Directory -Path $temporaryDirectory | Out-Null
    [System.IO.File]::WriteAllText($temporaryExecutable, 'test legacy executable')
    $temporaryHash = (Get-FileHash -LiteralPath $temporaryExecutable -Algorithm SHA256).Hash
    Assert-True (
        Test-LegacyExecutableOwnership `
            -ExecutablePath $temporaryExecutable `
            -ProjectLegacyPath $projectLegacyPath `
            -TrustedSha256 $temporaryHash
    ) 'an existing exact-name executable with the trusted hash should be recognized'
    $previousWhatIfPreference = $WhatIfPreference
    try {
        $WhatIfPreference = $true
        $whatIfOwnership = @(
            Test-LegacyExecutableOwnership `
                -ExecutablePath $temporaryExecutable `
                -ProjectLegacyPath $projectLegacyPath `
                -TrustedSha256 $temporaryHash
        )
        Assert-Equal 1 $whatIfOwnership.Count 'read-only ownership checks should not emit WhatIf noise'
        Assert-True ([bool]$whatIfOwnership[0]) 'read-only hash ownership checks should work under WhatIf'
    }
    finally {
        $WhatIfPreference = $previousWhatIfPreference
    }

    Assert-False (
        Test-LegacyExecutableOwnership `
            -ExecutablePath $temporaryExecutable `
            -ProjectLegacyPath $projectLegacyPath `
            -TrustedSha256 ('0' * 64)
    ) 'an executable with an untrusted hash should be rejected'
}
finally {
    if (Test-Path -LiteralPath $temporaryExecutable -PathType Leaf) {
        Remove-Item -LiteralPath $temporaryExecutable
    }
    if (Test-Path -LiteralPath $temporaryDirectory -PathType Container) {
        Remove-Item -LiteralPath $temporaryDirectory
    }
}

$expectedManifestPath = Join-Path $env:LOCALAPPDATA 'Programs\JableDownload\io.github.lindaoling.jable_download.json'
$missingRegistration = [pscustomobject]@{
    KeyExisted = $false
    DefaultValueExisted = $false
    DefaultValue = $null
    DefaultValueKind = $null
}
$ownedRegistration = [pscustomobject]@{
    KeyExisted = $true
    DefaultValueExisted = $true
    DefaultValue = $expectedManifestPath
    DefaultValueKind = 'String'
}
$foreignRegistration = [pscustomobject]@{
    KeyExisted = $true
    DefaultValueExisted = $true
    DefaultValue = 'C:\OtherApp\native-host.json'
    DefaultValueKind = 'String'
}
$invalidTypeRegistration = [pscustomobject]@{
    KeyExisted = $true
    DefaultValueExisted = $true
    DefaultValue = $expectedManifestPath
    DefaultValueKind = 'Binary'
}
$extraValueRegistration = [pscustomobject]@{
    KeyExisted = $true
    DefaultValueExisted = $true
    DefaultValue = $expectedManifestPath
    DefaultValueKind = 'String'
    AdditionalValueNames = @('metadata')
    SubKeyNames = @()
}
$subKeyRegistration = [pscustomobject]@{
    KeyExisted = $true
    DefaultValueExisted = $true
    DefaultValue = $expectedManifestPath
    DefaultValueKind = 'String'
    AdditionalValueNames = @()
    SubKeyNames = @('child')
}
Assert-False (Test-NativeHostRegistrationOwnership -Snapshot $missingRegistration -ExpectedManifestPath $expectedManifestPath) 'a missing key is not an owned registration'
Assert-True (Test-NativeHostRegistrationOwnership -Snapshot $ownedRegistration -ExpectedManifestPath $expectedManifestPath) 'the exact native host manifest should be recognized'
Assert-False (Test-NativeHostRegistrationOwnership -Snapshot $foreignRegistration -ExpectedManifestPath $expectedManifestPath) 'foreign native host paths should be rejected'
Assert-False (Test-NativeHostRegistrationOwnership -Snapshot $invalidTypeRegistration -ExpectedManifestPath $expectedManifestPath) 'non-string native host values should be rejected'
Assert-False (Test-NativeHostRegistrationOwnership -Snapshot $extraValueRegistration -ExpectedManifestPath $expectedManifestPath) 'native host keys with named values should be rejected'
Assert-False (Test-NativeHostRegistrationOwnership -Snapshot $subKeyRegistration -ExpectedManifestPath $expectedManifestPath) 'native host keys with subkeys should be rejected'
Assert-True (Test-RegistrySnapshotsEqual -First $ownedRegistration -Second $ownedRegistration) 'identical registry snapshots should compare equal'
Assert-False (Test-RegistrySnapshotsEqual -First $ownedRegistration -Second $foreignRegistration) 'changed default values should compare unequal'
Assert-False (Test-RegistrySnapshotsEqual -First $ownedRegistration -Second $extraValueRegistration) 'changed value-name sets should compare unequal'
Assert-False (Test-RegistrySnapshotsEqual -First $ownedRegistration -Second $subKeyRegistration) 'changed subkey sets should compare unequal'

Assert-Equal 'HKEY_CURRENT_USER\Software\Classes\m3u8dl' (ConvertTo-NativeRegistryPath -RegistryPath 'HKCU:\Software\Classes\m3u8dl') 'HKCU provider paths should convert for reg.exe'
Assert-Equal 'HKEY_LOCAL_MACHINE\Software\Classes\m3u8dl' (ConvertTo-NativeRegistryPath -RegistryPath 'HKLM:\Software\Classes\m3u8dl') 'HKLM provider paths should convert for reg.exe'
Assert-Equal 'HKEY_CURRENT_USER\Software\Classes\m3u8dl' (ConvertTo-NativeRegistryPath -RegistryPath 'HKEY_CURRENT_USER\Software\Classes\m3u8dl') 'native registry paths should remain stable'
Assert-Throws { ConvertTo-NativeRegistryPath -RegistryPath 'HKCR:\m3u8dl' } 'unsupported registry roots should be rejected'

$temporaryRegistryPath = 'HKCU:\Software\JableDownload.NativeHost.Tests.' + [Guid]::NewGuid().ToString('N')
$temporaryManifestPath = 'C:\JableDownload\Test\native-host.json'
try {
    Set-NativeHostRegistrationDefault `
        -RegistryPath $temporaryRegistryPath `
        -ManifestPath $temporaryManifestPath
    $temporarySnapshot = Get-NativeHostRegistrySnapshot -RegistryPath $temporaryRegistryPath
    Assert-True $temporarySnapshot.KeyExisted 'the registry writer should create the requested key'
    Assert-True $temporarySnapshot.DefaultValueExisted 'the registry writer should set the default value'
    Assert-Equal $temporaryManifestPath $temporarySnapshot.DefaultValue 'the registry writer should preserve the manifest path'
    Assert-Equal 'String' $temporarySnapshot.DefaultValueKind 'the registry writer should use REG_SZ'

    $expandStringSnapshot = [pscustomobject]@{
        KeyExisted = $true
        DefaultValueExisted = $true
        DefaultValue = '%TEMP%\JableDownload\native-host.json'
        DefaultValueKind = 'ExpandString'
        AdditionalValueNames = @()
        SubKeyNames = @()
    }
    Restore-NativeHostRegistrySnapshot -RegistryPath $temporaryRegistryPath -Snapshot $expandStringSnapshot
    $restoredSnapshot = Get-NativeHostRegistrySnapshot -RegistryPath $temporaryRegistryPath
    Assert-Equal $expandStringSnapshot.DefaultValue $restoredSnapshot.DefaultValue 'registry restore should preserve raw expand-string data'
    Assert-Equal 'ExpandString' $restoredSnapshot.DefaultValueKind 'registry restore should preserve REG_EXPAND_SZ'

    $withoutDefaultSnapshot = [pscustomobject]@{
        KeyExisted = $true
        DefaultValueExisted = $false
        DefaultValue = $null
        DefaultValueKind = $null
        AdditionalValueNames = @()
        SubKeyNames = @()
    }
    Restore-NativeHostRegistrySnapshot -RegistryPath $temporaryRegistryPath -Snapshot $withoutDefaultSnapshot
    $clearedSnapshot = Get-NativeHostRegistrySnapshot -RegistryPath $temporaryRegistryPath
    Assert-False $clearedSnapshot.DefaultValueExisted 'registry restore should remove a default value absent from the snapshot'
}
finally {
    if (Test-Path -LiteralPath $temporaryRegistryPath) {
        Remove-Item -LiteralPath $temporaryRegistryPath
    }
}

$checkScript = Join-Path $PSScriptRoot 'check-powershell.ps1'
$checkOutput = @(& $checkScript)
$successLine = @($checkOutput | Where-Object { $_ -match '^PowerShell syntax check passed: [0-9]+ scripts?\.$' })
Assert-True ($successLine.Count -eq 1) 'the syntax checker should print one success summary'

$invalidScriptName = ".check-powershell-invalid-$([Guid]::NewGuid().ToString('N')).ps1"
$invalidScriptPath = Join-Path $PSScriptRoot $invalidScriptName
try {
    [System.IO.File]::WriteAllText($invalidScriptPath, 'if (')
    $syntaxFailure = $null
    try {
        & $checkScript | Out-Null
    }
    catch {
        $syntaxFailure = $_.Exception.Message
    }
    Assert-True ($null -ne $syntaxFailure) 'the syntax checker should fail for an invalid script'
    Assert-True ($syntaxFailure.Contains($invalidScriptName)) 'syntax failures should identify the invalid file'
    Assert-True ($syntaxFailure.Contains('PowerShell syntax check failed')) 'syntax failures should include a clear summary'
}
finally {
    if (Test-Path -LiteralPath $invalidScriptPath -PathType Leaf) {
        Remove-Item -LiteralPath $invalidScriptPath
    }
}

Write-Output "PowerShell behavior tests passed: $script:assertionCount assertions."
