[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'High')]
param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^[a-p]{32}$')]
    [string]$ExtensionId,

    [Parameter(Mandatory = $true)]
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })]
    [string]$DownloaderPath,

    [Parameter(Mandatory = $true)]
    [ValidatePattern('^[A-Fa-f0-9]{64}$')]
    [string]$DownloaderSha256,

    [Parameter(Mandatory = $true)]
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })]
    [string]$FfmpegPath,

    [Parameter(Mandatory = $true)]
    [ValidatePattern('^[A-Fa-f0-9]{64}$')]
    [string]$FfmpegSha256,

    [switch]$Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RegistrySafety.ps1')

if (-not (Test-LowercaseExtensionId -ExtensionId $ExtensionId)) {
    throw 'ExtensionId must be exactly 32 lowercase characters in the range a-p.'
}

function Assert-FileHash([string]$Path, [string]$Expected) {
    $actual = Get-JableFileSha256 -Path $Path
    if (-not $actual.Equals($Expected, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "SHA-256 mismatch for $Path"
    }
    return $actual.ToUpperInvariant()
}

$hostRoot = Split-Path -Parent $PSScriptRoot
$projectRoot = Split-Path -Parent $hostRoot
$buildScript = Join-Path $PSScriptRoot 'build.ps1'
$builtHost = Join-Path $hostRoot 'bin\JableDownload.NativeHost.exe'
$extensionSource = Join-Path $projectRoot 'jable-chrome-extensions'
$resolvedDownloader = (Resolve-Path -LiteralPath $DownloaderPath).Path
$resolvedFfmpeg = (Resolve-Path -LiteralPath $FfmpegPath).Path
$verifiedDownloaderHash = Assert-FileHash $resolvedDownloader $DownloaderSha256
$verifiedFfmpegHash = Assert-FileHash $resolvedFfmpeg $FfmpegSha256
$validDownloaderName = [System.IO.Path]::GetFileName($resolvedDownloader) -ceq 'N_m3u8DL-RE.exe'
$validFfmpegName = [System.IO.Path]::GetFileName($resolvedFfmpeg) -ceq 'ffmpeg.exe'
if (-not $validDownloaderName -or -not $validFfmpegName) {
    throw 'Dependency file names must be exactly N_m3u8DL-RE.exe and ffmpeg.exe.'
}

if (-not (Test-Path -LiteralPath $builtHost -PathType Leaf)) {
    throw "Native Host has not been built. Run: $buildScript"
}
if (-not (Test-Path -LiteralPath (Join-Path $extensionSource 'manifest.json') -PathType Leaf)) {
    throw 'The unpacked Chrome extension source is missing.'
}

$programsRoot = Join-Path $env:LOCALAPPDATA 'Programs'
$installRoot = Join-Path $programsRoot 'JableDownload'
$registryPath = 'HKCU:\Software\Google\Chrome\NativeMessagingHosts\io.github.lindaoling.jable_download'
$nativeManifestPath = Join-Path $installRoot 'io.github.lindaoling.jable_download.json'
$registrySnapshot = Get-NativeHostRegistrySnapshot -RegistryPath $registryPath
if (
    $registrySnapshot.KeyExisted -and
    -not (Test-NativeHostRegistrationOwnership -Snapshot $registrySnapshot -ExpectedManifestPath $nativeManifestPath)
) {
    throw 'The Native Messaging Host registry key belongs to another installation; refusing to overwrite it.'
}
$origin = "chrome-extension://$ExtensionId/"
if ((Test-Path -LiteralPath $installRoot) -and -not $Force) {
    throw 'An installation already exists. Re-run with -Force to archive and replace it.'
}

if ($PSCmdlet.ShouldProcess($installRoot, 'Install per-user Native Messaging Host and register it for Chrome')) {
    New-Item -ItemType Directory -Path $programsRoot -Force | Out-Null
    $suffix = [Guid]::NewGuid().ToString('N').Substring(0, 8)
    $stagingRoot = "$installRoot.staging-$suffix"
    $backupRoot = "$installRoot.backup-$(Get-Date -Format 'yyyyMMdd-HHmmss')-$suffix"
    $stagingVendor = Join-Path $stagingRoot 'vendor'
    $stagingScripts = Join-Path $stagingRoot 'scripts'
    New-Item -ItemType Directory -Path $stagingVendor -Force | Out-Null
    New-Item -ItemType Directory -Path $stagingScripts -Force | Out-Null

    Copy-Item -LiteralPath $builtHost -Destination (Join-Path $stagingRoot 'JableDownload.NativeHost.exe')
    Copy-Item -LiteralPath $extensionSource -Destination (Join-Path $stagingRoot 'extension') -Recurse
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'RegistrySafety.ps1') -Destination $stagingScripts
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'uninstall.ps1') -Destination $stagingScripts
    Copy-Item -LiteralPath $resolvedDownloader -Destination (Join-Path $stagingVendor 'N_m3u8DL-RE.exe')
    Copy-Item -LiteralPath $resolvedFfmpeg -Destination (Join-Path $stagingVendor 'ffmpeg.exe')
    Assert-FileHash (Join-Path $stagingVendor 'N_m3u8DL-RE.exe') $verifiedDownloaderHash | Out-Null
    Assert-FileHash (Join-Path $stagingVendor 'ffmpeg.exe') $verifiedFfmpegHash | Out-Null
    Copy-Item -LiteralPath (Join-Path $projectRoot 'LICENSE') -Destination (Join-Path $stagingRoot 'LICENSE')
    $noticesPath = Join-Path $projectRoot 'THIRD_PARTY_NOTICES.md'
    if (Test-Path -LiteralPath $noticesPath -PathType Leaf) {
        Copy-Item -LiteralPath $noticesPath -Destination (Join-Path $stagingRoot 'THIRD_PARTY_NOTICES.md')
    }

    $configuration = [ordered]@{
        allowedOrigin = $origin
        downloaderSha256 = $verifiedDownloaderHash
        ffmpegSha256 = $verifiedFfmpegHash
    } | ConvertTo-Json
    [System.IO.File]::WriteAllText(
        (Join-Path $stagingRoot 'native-host-config.json'),
        $configuration,
        [System.Text.UTF8Encoding]::new($false))

    $nativeManifest = [ordered]@{
        name = 'io.github.lindaoling.jable_download'
        description = 'Jable Download Native Messaging Host'
        path = (Join-Path $installRoot 'JableDownload.NativeHost.exe')
        type = 'stdio'
        allowed_origins = @($origin)
    } | ConvertTo-Json -Depth 4
    [System.IO.File]::WriteAllText(
        (Join-Path $stagingRoot 'io.github.lindaoling.jable_download.json'),
        $nativeManifest,
        [System.Text.UTF8Encoding]::new($false))

    $previousInstallArchived = $false
    $newInstallActivated = $false
    $registrationWriteAttempted = $false
    try {
        if (Test-Path -LiteralPath $installRoot) {
            Move-Item -LiteralPath $installRoot -Destination $backupRoot
            $previousInstallArchived = $true
        }
        Move-Item -LiteralPath $stagingRoot -Destination $installRoot
        $newInstallActivated = $true
        $currentRegistrySnapshot = Get-NativeHostRegistrySnapshot -RegistryPath $registryPath
        if (-not (Test-RegistrySnapshotsEqual -First $registrySnapshot -Second $currentRegistrySnapshot)) {
            throw 'The Native Messaging Host registry key changed during installation; refusing to overwrite it.'
        }
        $registrationWriteAttempted = $true
        Set-NativeHostRegistrationDefault -RegistryPath $registryPath -ManifestPath $nativeManifestPath
    }
    catch {
        $installError = $_.Exception
        $rollbackFailures = New-Object System.Collections.Generic.List[string]
        if ($registrationWriteAttempted) {
            try {
                $currentRegistrySnapshot = Get-NativeHostRegistrySnapshot -RegistryPath $registryPath
                $writtenRegistrySnapshot = [pscustomobject]@{
                    KeyExisted = $true
                    DefaultValueExisted = $true
                    DefaultValue = $nativeManifestPath
                    DefaultValueKind = 'String'
                    AdditionalValueNames = @()
                    SubKeyNames = @()
                }
                if (Test-RegistrySnapshotsEqual -First $currentRegistrySnapshot -Second $writtenRegistrySnapshot) {
                    Restore-NativeHostRegistrySnapshot -RegistryPath $registryPath -Snapshot $registrySnapshot
                }
                elseif (-not (
                    Test-RegistrySnapshotsEqual -First $currentRegistrySnapshot -Second $registrySnapshot
                )) {
                    $rollbackFailures.Add('registry changed after the write attempt; it was not overwritten during rollback')
                }
            }
            catch {
                $rollbackFailures.Add("registry: $($_.Exception.Message)")
            }
        }

        $failedRoot = "$installRoot.failed-$suffix"
        if ($newInstallActivated -and (Test-Path -LiteralPath $installRoot)) {
            try {
                Move-Item -LiteralPath $installRoot -Destination $failedRoot
            }
            catch {
                $rollbackFailures.Add("new installation: $($_.Exception.Message)")
            }
        }
        if ($previousInstallArchived -and (Test-Path -LiteralPath $backupRoot)) {
            try {
                Move-Item -LiteralPath $backupRoot -Destination $installRoot
            }
            catch {
                $rollbackFailures.Add("previous installation: $($_.Exception.Message)")
            }
        }

        if ($rollbackFailures.Count -gt 0) {
            $rollbackMessage = $rollbackFailures -join '; '
            throw "Installation failed: $($installError.Message). Rollback also failed: $rollbackMessage"
        }
        throw $installError
    }

    Write-Output "Installed Native Host for $origin"
    Write-Output "Chrome load-unpacked directory: $(Join-Path $installRoot 'extension')"
    Write-Output "Uninstaller: $(Join-Path $installRoot 'scripts\uninstall.ps1')"
    if (Test-Path -LiteralPath $backupRoot) {
        Write-Output "Previous installation archived at: $backupRoot"
    }
}
