# One-command Windows installation

## Objective

Let a Windows 10/11 x64 user run one PowerShell `curl.exe` command, wait for the required components to be installed for the current user, then load one printed extension directory in Chrome and download immediately.

## Public command

```powershell
curl.exe -fsSL "https://raw.githubusercontent.com/zammel1987/jable-downloader/main/install.ps1" -o "$env:TEMP\jable-install.ps1"; if ($LASTEXITCODE -ne 0) { throw 'Installer download failed.' }; powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$env:TEMP\jable-install.ps1"
```

The downloaded script is saved before execution, and a failed `curl.exe` call stops before PowerShell can run a stale temporary file. The project will not recommend `Invoke-Expression` or a direct pipe into PowerShell.

## Components and integrity

- Project source: resolve the current `main` commit through the GitHub API, validate the 40-character commit SHA, then download that immutable commit archive.
- N_m3u8DL-RE: `v0.6.0-beta` Windows x64 release archive, SHA-256 `3825fd42ee502f98a9378f6fdddb2f7822709f521806214f466db6935c950f1a`.
- FFmpeg: BtbN retained build `autobuild-2026-07-31-14-10`, FFmpeg 8.1 x64 LGPL static archive, SHA-256 `089e4169e93b2b3f3acbfced3c0704d24276a225641bdda04d796d28b07a2a38`.
- Every URL must use HTTPS and an allow-listed GitHub host. Both third-party archives must match their pinned hashes before extraction.

## Installation behavior

- Require Windows x64 and PowerShell 5.1 or newer; do not require administrator access, `winget`, Git, Node.js, or a separately installed .NET SDK.
- Build and self-test the Native Host with the Windows .NET Framework compiler already used by the project.
- Install the Host, verified downloader binaries, notices, and unpacked extension under `%LOCALAPPDATA%\Programs\JableDownload`.
- Register only the checked-in stable Chrome extension ID and retain the existing exact-origin Native Messaging boundary.
- Archive and replace a prior managed installation using the existing rollback-capable installer.
- Remove only the installer-created GUID temporary directory in a `finally` block.
- Print the exact `%LOCALAPPDATA%\Programs\JableDownload\extension` directory for Chrome's “Load unpacked” action.

## First-use behavior

- If the user has not configured a custom directory in extension options, requests use a reserved native-contract token.
- The Host resolves that token to `%USERPROFILE%\Downloads\Jable`, creates that subdirectory, and applies the same protected-directory validation as custom paths.
- A valid custom directory stored by the existing options page continues to override the default.

## Commands and project structure

- Syntax and behavior tests: `npm run check:powershell && npm run test:powershell`
- Extension tests: `npm test`
- Native Host build/self-test: `npm run test:host`
- Complete gate: `npm run check`
- Public bootstrap: `install.ps1`
- Per-user transactional installer: `native-host/scripts/install.ps1`
- Tests: `tests/*.test.cjs`, `scripts/test-powershell.ps1`, and Native Host self-tests

## Code style and boundaries

```powershell
$actualHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $Path).Hash
if (-not $actualHash.Equals($ExpectedHash, [StringComparison]::OrdinalIgnoreCase)) {
    throw "SHA-256 mismatch for $Path"
}
```

- Always: validate remote data, URLs, archive hashes, extracted file cardinality, paths, and extension ID before installation.
- Ask first: publishing a release, changing external GitHub state, or automatically operating Chrome.
- Never: execute content returned by an API, use moving third-party assets, weaken `allowed_origins`, install machine-wide, or commit downloaded binaries/private keys.

## Success criteria

- The public command installs all components without Git, Node.js, `winget`, or manual hash entry.
- Loading the printed extension directory produces the expected stable ID.
- A fresh extension can download to `Downloads\Jable` without opening options first.
- Custom download directories and existing secure/manual installation remain supported.
- Offline tests prove URL allow-listing, hash rejection, stable-ID matching, archive selection, default-directory resolution, and extension packaging.
- `npm run check` passes without downloaded binaries entering Git.

## Sources

- Chrome stable development ID: https://developer.chrome.com/docs/extensions/reference/manifest/key
- N_m3u8DL-RE release: https://github.com/nilaoda/N_m3u8DL-RE/releases/tag/v0.6.0-beta
- BtbN release archive: https://github.com/BtbN/FFmpeg-Builds/releases/tag/autobuild-2026-07-31-14-10
- PowerShell archive extraction: https://learn.microsoft.com/powershell/module/microsoft.powershell.archive/expand-archive

## Open questions

None. The defaults above are intentionally conservative and remain user-overridable where the existing UI already supports customization.
