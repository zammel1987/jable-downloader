[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-JableInstallerMetadata {
    return [pscustomobject]@{
        ExtensionId = 'pgbkhcpamgfoenkeofgnalckfedildgk'
        ProjectCommitApi = 'https://api.github.com/repos/zammel1987/jable-downloader/commits/main'
        DownloaderArchiveUrl = 'https://github.com/nilaoda/N_m3u8DL-RE/releases/download/v0.6.0-beta/N_m3u8DL-RE_v0.6.0-beta_win-x64_20260629.zip'
        DownloaderArchiveSha256 = '3825FD42EE502F98A9378F6FDDDB2F7822709F521806214F466DB6935C950F1A'
        FfmpegArchiveUrl = 'https://github.com/BtbN/FFmpeg-Builds/releases/download/autobuild-2026-07-31-14-10/ffmpeg-n8.1.2-34-g9b6c8969e0-win64-lgpl-8.1.zip'
        FfmpegArchiveSha256 = '089E4169E93B2B3F3ACBFCED3C0704D24276A225641BDDA04D796D28B07A2A38'
    }
}

function Test-JableTrustedDownloadUri {
    param([Parameter(Mandatory = $true)][string]$Uri)

    try {
        $parsed = [Uri]$Uri
    }
    catch {
        return $false
    }
    if (-not $parsed.IsAbsoluteUri -or $parsed.Scheme -cne 'https' -or -not $parsed.IsDefaultPort) {
        return $false
    }
    if (-not [string]::IsNullOrEmpty($parsed.UserInfo) -or -not [string]::IsNullOrEmpty($parsed.Fragment)) {
        return $false
    }
    return @('api.github.com', 'codeload.github.com', 'github.com') -ccontains $parsed.DnsSafeHost
}

function Assert-JableFileHash {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$ExpectedSha256
    )

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf) -or
        $ExpectedSha256 -notmatch '^[A-Fa-f0-9]{64}$') {
        throw "Cannot verify the downloaded file: $Path"
    }
    $actual = (Get-FileHash -Algorithm SHA256 -LiteralPath $Path).Hash
    if (-not $actual.Equals($ExpectedSha256, [StringComparison]::OrdinalIgnoreCase)) {
        throw "SHA-256 mismatch for $Path"
    }
}

function Find-JableSingleFile {
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [Parameter(Mandatory = $true)][string]$FileName
    )

    $matches = @(
        Get-ChildItem -LiteralPath $Root -File -Recurse |
            Where-Object { $_.Name -ceq $FileName }
    )
    if ($matches.Count -ne 1) {
        throw "Expected exactly one $FileName in the verified archive, found $($matches.Count)."
    }
    return $matches[0].FullName
}

function Get-JableChromeExtensionId {
    param([Parameter(Mandatory = $true)][string]$ManifestPath)

    $manifest = Get-Content -LiteralPath $ManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($null -eq $manifest -or $manifest.key -isnot [string] -or
        $manifest.key -notmatch '^[A-Za-z0-9+/]+={0,2}$') {
        throw 'The extension manifest does not contain a valid public key.'
    }
    try {
        $keyBytes = [Convert]::FromBase64String($manifest.key)
    }
    catch {
        throw 'The extension manifest public key is malformed.'
    }

    $sha256 = [Security.Cryptography.SHA256]::Create()
    try {
        $digest = $sha256.ComputeHash($keyBytes)
    }
    finally {
        $sha256.Dispose()
    }
    $builder = New-Object Text.StringBuilder
    for ($index = 0; $index -lt 16; $index++) {
        [void]$builder.Append([char](97 + ($digest[$index] -shr 4)))
        [void]$builder.Append([char](97 + ($digest[$index] -band 15)))
    }
    return $builder.ToString()
}

function Invoke-JableDownloadFile {
    param(
        [Parameter(Mandatory = $true)][string]$Uri,
        [Parameter(Mandatory = $true)][string]$Destination
    )

    if (-not (Test-JableTrustedDownloadUri -Uri $Uri)) {
        throw "Refusing an untrusted download URL: $Uri"
    }
    Invoke-WebRequest `
        -Uri $Uri `
        -OutFile $Destination `
        -UseBasicParsing `
        -Headers @{ 'User-Agent' = 'JableDownloadInstaller/1.0' }
}

function Get-JableMainCommitSha {
    param([Parameter(Mandatory = $true)][string]$ApiUri)

    if (-not (Test-JableTrustedDownloadUri -Uri $ApiUri)) {
        throw 'The project commit API URL is not trusted.'
    }
    $response = Invoke-WebRequest `
        -Uri $ApiUri `
        -UseBasicParsing `
        -Headers @{ 'User-Agent' = 'JableDownloadInstaller/1.0' }
    $payload = $response.Content | ConvertFrom-Json
    if ($null -eq $payload -or $payload.sha -isnot [string] -or $payload.sha -notmatch '^[a-f0-9]{40}$') {
        throw 'GitHub returned an invalid project commit identifier.'
    }
    return $payload.sha
}

function Remove-JableInstallerTemporaryDirectory {
    param([Parameter(Mandatory = $true)][string]$Path)

    $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
    $candidate = [IO.Path]::GetFullPath($Path)
    $leaf = Split-Path -Leaf $candidate
    if (-not $candidate.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -or
        $leaf -notmatch '^jable-online-install-[a-f0-9]{32}$') {
        throw "Refusing to remove an unexpected temporary directory: $candidate"
    }
    if (Test-Path -LiteralPath $candidate -PathType Container) {
        Remove-Item -LiteralPath $candidate -Recurse -Force
    }
}

function Invoke-JableOnlineInstall {
    $osVersion = [Environment]::OSVersion.Version
    if ($env:OS -cne 'Windows_NT' -or
        -not [Environment]::Is64BitOperatingSystem -or
        $osVersion.Major -lt 10) {
        throw 'The one-command installer requires 64-bit Windows 10 or 11.'
    }
    if ($PSVersionTable.PSVersion.Major -lt 5) {
        throw 'PowerShell 5.1 or newer is required.'
    }

    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $metadata = Get-JableInstallerMetadata
    $workingRoot = Join-Path ([IO.Path]::GetTempPath()) "jable-online-install-$([Guid]::NewGuid().ToString('N'))"
    try {
        New-Item -ItemType Directory -Path $workingRoot | Out-Null
        $sourceArchive = Join-Path $workingRoot 'project.zip'
        $downloaderArchive = Join-Path $workingRoot 'downloader.zip'
        $ffmpegArchive = Join-Path $workingRoot 'ffmpeg.zip'
        $sourceExtractRoot = Join-Path $workingRoot 'project'
        $downloaderExtractRoot = Join-Path $workingRoot 'downloader'
        $ffmpegExtractRoot = Join-Path $workingRoot 'ffmpeg'

        Write-Output 'Resolving the current Jable Download source revision...'
        $commitSha = Get-JableMainCommitSha -ApiUri $metadata.ProjectCommitApi
        $sourceUri = "https://codeload.github.com/zammel1987/jable-downloader/zip/$commitSha"
        Invoke-JableDownloadFile -Uri $sourceUri -Destination $sourceArchive

        Write-Output 'Downloading pinned N_m3u8DL-RE and FFmpeg packages...'
        Invoke-JableDownloadFile -Uri $metadata.DownloaderArchiveUrl -Destination $downloaderArchive
        Invoke-JableDownloadFile -Uri $metadata.FfmpegArchiveUrl -Destination $ffmpegArchive
        Assert-JableFileHash -Path $downloaderArchive -ExpectedSha256 $metadata.DownloaderArchiveSha256
        Assert-JableFileHash -Path $ffmpegArchive -ExpectedSha256 $metadata.FfmpegArchiveSha256

        Expand-Archive -LiteralPath $sourceArchive -DestinationPath $sourceExtractRoot
        Expand-Archive -LiteralPath $downloaderArchive -DestinationPath $downloaderExtractRoot
        Expand-Archive -LiteralPath $ffmpegArchive -DestinationPath $ffmpegExtractRoot

        $projectRoots = @(
            Get-ChildItem -LiteralPath $sourceExtractRoot -Directory |
                Where-Object {
                    (Test-Path -LiteralPath (Join-Path $_.FullName 'native-host\scripts\build.ps1') -PathType Leaf) -and
                    (Test-Path -LiteralPath (Join-Path $_.FullName 'jable-chrome-extensions\manifest.json') -PathType Leaf)
                }
        )
        if ($projectRoots.Count -ne 1) {
            throw 'The project archive does not contain one valid source root.'
        }
        $projectRoot = $projectRoots[0].FullName
        $manifestPath = Join-Path $projectRoot 'jable-chrome-extensions\manifest.json'
        $archiveExtensionId = Get-JableChromeExtensionId -ManifestPath $manifestPath
        if (-not $archiveExtensionId.Equals($metadata.ExtensionId, [StringComparison]::Ordinal)) {
            throw 'The project archive extension ID does not match the installer registration.'
        }
        $downloaderPath = Find-JableSingleFile -Root $downloaderExtractRoot -FileName 'N_m3u8DL-RE.exe'
        $ffmpegPath = Find-JableSingleFile -Root $ffmpegExtractRoot -FileName 'ffmpeg.exe'

        Write-Output 'Building and self-testing the Native Host...'
        & (Join-Path $projectRoot 'native-host\scripts\build.ps1') -RunSelfTest

        Write-Output 'Installing for the current Windows user...'
        $installParameters = @{
            ExtensionId = $metadata.ExtensionId
            DownloaderPath = $downloaderPath
            DownloaderSha256 = (Get-FileHash -Algorithm SHA256 -LiteralPath $downloaderPath).Hash
            FfmpegPath = $ffmpegPath
            FfmpegSha256 = (Get-FileHash -Algorithm SHA256 -LiteralPath $ffmpegPath).Hash
            Force = $true
            Confirm = $false
        }
        & (Join-Path $projectRoot 'native-host\scripts\install.ps1') @installParameters

        $installRoot = Join-Path $env:LOCALAPPDATA 'Programs\JableDownload'
        Write-Output ''
        Write-Output 'Installation completed.'
        Write-Output "Chrome load-unpacked directory: $(Join-Path $installRoot 'extension')"
        Write-Output "Default download directory: $(Join-Path ([Environment]::GetFolderPath('UserProfile')) 'Downloads\Jable')"
    }
    finally {
        Remove-JableInstallerTemporaryDirectory -Path $workingRoot
    }
}

if ($MyInvocation.InvocationName -ne '.') {
    Invoke-JableOnlineInstall
}
