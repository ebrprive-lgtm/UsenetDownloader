# Changelog
 ## 1.0.5

### Features
- Bumped internal app and package version metadata to 1.0.5.
- Added per-article retry limits and configurable exponential backoff for transient NNTP failures; retry events are recorded in persistent per-download logs.
- Added opt-in cleanup of old, untracked resume and staged-NZB folders, with a path/size/date preview and confirmation for manual removal.
- Added a redacted diagnostics ZIP export with recent logs and settings/server validation details.
- Added configurable retention for successfully verified PAR2 sets and successfully extracted RAR archives.
- Added persistent aggregate completed-data, average-speed, and server-availability statistics.
- Added a confirmed action to remove a failed RAR download's related output files, extracted folders, and saved retry data while keeping its NZB and card.
- Clicking the app version opens this changelog; Shift-click still forces the latest release installation for update testing.

### Fixes
- Fixed multipart RAR extraction to start from PART1 and report damaged entries without leaving download cards stuck in extraction.
- Moved the version string to the bottom-right corner and removed the aggregate statistics footer text.
- Removed the confirmation dialog from the Clear History action.
- Vertically centered the empty-queue message within the available download area.
- Added a dismiss button to main-window notices.

## 1.0.4
- Added persistent download history and per-download logs, with pause/resume, queue reordering, cancellation, and retry from saved article segments.
- Added transfer speed, elapsed time, and ETA; shared bandwidth limiting; scheduled downloads; disk-space warnings; and completion/failure notifications.
- Expanded automated unit tests across downloader services, models, settings, NNTP behavior, archive handling, and PAR2 processing.
- Updated the internal and package version metadata to 1.0.4.

## 1.0.3
- Added a GitHub Actions release workflow to build and publish packaged Windows releases.

## 1.0.2
- Added an in-app version display and a GitHub release check with a link to newer releases.
- Reorganized Settings into categories and improved window positioning, dragging, and application structure.

## 1.0.1
- Added built-in password-aware extraction for downloaded RAR archives and improved PAR2 recovery handling.
- Improved Settings and prepared the VS Code WinApp debugging and release documentation.

## 1.0.0
- Released the initial C#/WinUI 3 NZB downloader with NNTP TLS/authentication, parallel article downloads, NZB browse and drag-and-drop, and RAR-contained NZB import.
- Added yEnc file assembly, destination and server settings, Windows Password Vault credential storage, and optional PAR2 verification and repair.
