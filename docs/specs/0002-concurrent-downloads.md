# Concurrent video downloads

## Objective

Allow up to 10 different Jable tabs to download different videos at the same time without weakening the existing Native Messaging security boundary.

## Behavior

- The extension accepts at most 10 active video downloads globally.
- A tab can own only one active download. A repeated request from that tab returns `BUSY`.
- The 11th active download returns `BUSY`; a completed, failed, disconnected, or rejected task releases its slot.
- The Native Host independently enforces the same 10-task limit across its separate processes.
- Each video keeps the existing downloader `--thread-count 4` setting, so the upper bound is 10 downloader processes and about 40 segment connections.
- Existing progress, completion, failure, timeout, and old-Host fallback behavior remains unchanged per task.

## Implementation boundaries

- Keep the existing extension and Native Host architecture; add no dependency and no new permission.
- Use bounded file locks in `%LOCALAPPDATA%\JableDownload` for cross-process Host slots.
- Preserve all existing input validation, fixed downloader arguments, restricted proxying, and sanitized responses.
- Do not automatically install or update the user-level Native Host as part of the source change.

## Verification

- Extension tests accept 10 tabs, reject the 11th, reject a second request from the same tab, and reuse a released slot.
- Native Host self-tests acquire 10 independent leases, reject the 11th, and reacquire a released lease.
- Run the complete `npm run check` quality gate.

## Success criteria

Ten tabs can start distinct downloads concurrently, progress remains isolated to each initiating document, capacity cannot exceed 10 even across Native Host processes, and all existing checks pass.
