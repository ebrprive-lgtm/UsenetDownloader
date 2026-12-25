# Usenet Downloader

**English** | [Nederlands](docs/USER_MANUAL.nl.md) | [Changelog](CHANGELOG.md) | [Wijzigingen (Nederlands)](CHANGELOG.nl.md)

### Windows x64 user manual

Download the latest [single-file Windows x64 release](https://github.com/ebrprive-lgtm/UsenetDownloader/releases/latest).

> **Example data only:** Every server, username, path, and download name shown in this guide is fictional. `news.example.net` is a reserved example domain. Replace the examples in the app with details from your own provider; do not copy them as real connection settings.

![Illustration of the main Usenet Downloader window with fictional downloads](docs/images/main-window.svg)

## What the app does

Usenet Downloader reads NZB files, retrieves their articles over NNTP, and assembles the output files in your chosen folder. You can queue several NZBs at once, limit connections to your provider, cancel active work, and optionally use PAR2 to verify or repair downloaded files.

| Capability | What to expect |
| --- | --- |
| Add NZBs | Browse for one or more `.nzb` files, or drag NZB files onto the app. |
| Import from RAR | Drop a `.rar` archive to queue any `.nzb` entries inside it. Other archive contents are ignored. |
| Track downloads | Each NZB has a persistent progress card with transfer speed, elapsed time, and estimated time remaining. |
| Control transfers | Pause or cancel individual downloads, pause/resume the whole queue, reorder jobs, retry using saved segments, limit bandwidth, or schedule a local-time download window. |
| Retry transient NNTP failures | Configure per-article retry limits and exponential backoff; retry events are kept in each download's persistent log. |
| Check disk space | Estimate selected NZB sizes and ask before queueing if the destination may not have enough free space. |
| Get notified | Show a Windows notification when a download completes or fails, with an action to open the download folder. |
| Extract downloaded RARs | Optionally extract automatically after PAR2 processing, or open an archive manually. Try passwords from Settings in order; downloaded RAR files are kept. |
| Recover files | Optionally configure `par2.exe` to verify and repair PAR2 sets. |
| Retain verified files | Optionally keep verified PAR2 sets and successfully extracted RAR archives for a configured number of days before automatic cleanup. |
| Clean abandoned data | Optionally remove old, untracked resume and staged-NZB folders; preview paths, sizes, and modification times before manual removal. |
| Recover the queue | Persist queued downloads and article checkpoints; automatically resume interrupted jobs after the server passes its startup connection test (configurable in Settings). |

## 1. Configure your NNTP server

1. Open **Settings** with the gear button in the main window. Settings open in a separate window.
2. Enter your provider's server name, port, TLS choice, and optional login.
3. Choose a download folder.
4. Set the connection limits to values supported by your provider.
5. Select **Test connection**. A successful result appears in green; a failure appears in red. Hover over the result to see the full reason.
Settings are saved automatically as you edit them. Use **Close** in the top-right corner when you are done.
The **Add NZB** button stays disabled until the current server settings pass **Test connection**. Changing the server, port, TLS, username, or password requires a new successful test.

Settings use a two-column layout: choose **Usenet server**, **Downloads**, **Archive extraction**, **PAR2 recovery**, or **Logging** from the category list on the left.
The **Logging** category shows NZB reading, file-phase changes, download outcomes, PAR2 checks, RAR extraction/password-attempt outcomes, and connection-test stages/errors for the current app session. It does not log every article or progress percentage. Password values are never logged. Use **Clear** or **Copy**; the in-memory log keeps up to 500 recent entries. Each download card also has its own persistent log of the latest 200 events; clearing the session log does not clear card logs. **Export diagnostics** saves recent app/download logs plus settings and server-test validation details to a ZIP. Credentials, server/account values, local paths, and download names are redacted or omitted; inspect the bundle before sharing it.

The illustration below uses made-up values. A common configuration pattern is TLS on port `563`, but providers differ; follow your provider's instructions.

![Illustration of Settings with fictional NNTP values](docs/images/settings-window.svg)

| Setting | Meaning |
| --- | --- |
| **Server name** | Your provider's NNTP host name. |
| **Port** | The NNTP port supplied by your provider. |
| **Use TLS encryption** | Enable encrypted NNTP when required by your provider. |
| **Username / Password** | Optional account credentials. The password is entered in a masked field. |
| **Archive passwords** | Optional RAR passwords, one per line. Stored in Windows Password Vault. |
| **Download folder** | Destination for assembled files and PAR2 recovery files. |
| **Threads per download** | Maximum article workers used by one NZB at a time. |
| **Maximum server connections** | Shared connection ceiling across all active NZB downloads. |
| **Simultaneous downloads** | Maximum number of NZBs the app processes concurrently. |
| **Maximum automatic retries per article** | `0` disables automatic retries; values from `1` to `10` limit retries after temporary NNTP failures. |
| **Initial retry backoff (seconds)** | `0` retries immediately; otherwise the delay doubles after each failure and is capped at five minutes. |
| **Maximum download speed** | Shared bandwidth limit in KB/s; `0` means unlimited. |
| **Download schedule** | Optional local-time window; overnight windows are supported. No new article requests start outside the window; in-flight requests finish before waiting. |
| **Desktop notifications** | Show a Windows notification when a download completes or fails. |
| **Automatically resume unfinished downloads** | Retry queued or active downloads restored after an app restart, after the server passes its startup connection test. |
| **Verified-file retention (days)** | `0` preserves current cleanup behavior. A value from `1` to `3650` delays cleanup of PAR2 sets until after successful verification and RAR volumes until after successful extraction; due cleanup is retried when the app starts and hourly while it is open. |
| **Automatically remove untracked temporary and resume folders** | Opt-in cleanup of app-created, unreferenced folders older than the configured minimum age, at startup and hourly. Preview lists paths, sizes, and last-modified times; manual deletion requires confirmation. Download history and retry data still in use are protected. |
| **Automatically extract downloaded RAR archives** | Extract RAR outputs after PAR2 processing; archives are retained. |
| **PAR2 executable** | Path to `par2.exe`, or leave the default if it is available on `PATH`. |

### Example settings (fictional)

| Field | Example value |
| --- | --- |
| Server | `news.example.net` |
| Port / TLS | `563` / enabled |
| Username | `demo-user` |
| Password | `********` |
| Download folder | `C:\Users\Example\Downloads\Usenet` |
| Threads / connections / simultaneous NZBs | `4` / `8` / `2` |
| PAR2 tool | `par2.exe` |

The example username and password are placeholders, not credentials. Settings are saved on the current Windows account; the password is stored separately in Windows Password Vault. The connection test times out after 15 seconds rather than waiting indefinitely.

## 2. Add NZB files

### Browse

Select **Add NZB** in the main window and choose one or more NZB files.

### Drag and drop

- Drop `.nzb` files anywhere on the main window to queue them.
- Dropping an NZB with the same path or file contents as one already queued or completed does not create a duplicate download; the app reports that it was skipped.
- Drop a `.rar` archive to find and queue its embedded `.nzb` files. The archive itself and all non-NZB entries are ignored.
- NZBs inside a RAR are extracted to temporary staging folders and removed after their download finishes, is cancelled, or fails.
- To keep archive extraction bounded, each embedded NZB is limited to 32 MiB and all embedded NZBs together are limited to 128 MiB per archive. Malformed, encrypted, or oversized archives report an import error.

The empty queue shows a reminder in the center of the download area. If the Usenet server or PAR2 executable is missing, it identifies the missing setting and provides an **Open Settings** button. Adding NZBs is blocked until a Usenet server is configured; a missing PAR2 executable is reported, but downloads can still be queued without PAR2 repair. New queue entries appear above older entries.

## 3. Monitor and control the queue

![Illustration of success, active, and failed download cards using fictional filenames](docs/images/main-window.svg)

- **Progress bar and status** show the current activity for each NZB.
- Select the app version at the bottom-right to view the formatted changelog. The [English changelog](CHANGELOG.md) is rendered on GitHub and linked at the top of this README; a [Dutch translation](CHANGELOG.nl.md) is available as well.
- When GitHub has a newer stable release, an underlined update link appears immediately to the left of the version. Selecting it downloads and verifies the official executable with progress, then restarts into the update. An internet connection is needed to check for and download updates.
- Shift-click the version string to force-install the latest release, even when it matches the current version. This is intended for testing the update flow.
- **Green card** means the download completed. **Red card** means it failed or was cancelled. Active cards keep the neutral background.
- **Warning text** appears in small text on the card, including when warnings occurred before a later failure. Hover over the summary for its full text when it is truncated.
- Select **Log** on a card to open its wide, resizable event window. Automatic transient NNTP retries are recorded there with article and attempt details; the log is persisted with the card. Use **Copy** to copy the log; its window location and size are remembered between sessions.
- Use **Pause queue** to pause active downloads between article requests and keep queued jobs from starting. **Resume queue** resumes paused jobs and starts the next queued NZBs.
- Select the **X** on an active card to cancel it. Cancellation stops that download; it does not delete files already written.
- Select **Retry** on a failed card to try the NZB again with the current settings. Per-article automatic retries and exponential backoff are configured in Settings.
- Select the **X** on a finished card to remove the card and its saved log. It does not delete the downloaded output.
- Select the **play** button to open the first available output using its Windows file association. Executable (`.exe`) and PAR2 files are not opened. For a downloaded `.rar`, the app starts multipart extraction from PART1, tries each Archive password in Settings, and opens the extracted folder; extraction can run automatically after PAR2 processing or when you select **play**. If a volume is missing or an entry is damaged, the card reports the extraction failure, turns light red, and remains removable. Automatic extraction keeps the downloaded archives. If manual extraction fails with every password, the app opens the RAR with the default Windows app.
- Select the **folder** button beside **Add NZB** to open the configured download folder.
- Select the **gear** button to open Settings.
- Drag the blank area beside the app name to move the window; double-click it to switch between full screen and windowed mode.
- Select the **Close** button beside Settings to exit the app.

Download cards and their logs are saved between app sessions. Completed, cancelled, and failed cards return with their last status. By default, downloads that were queued or active when the app closed resume automatically after the configured Usenet server passes its startup connection test. Turn off **Automatically resume unfinished downloads** in Settings to restore them as retryable cards instead. Completed article segments are reused when resuming.

## 4. Tune download concurrency

Use the connection controls in Settings to balance speed with your provider's limits:

1. **Threads per download** controls parallel article retrieval for each NZB.
2. **Maximum server connections** is the total NNTP connection limit shared by all active NZBs.
3. **Simultaneous downloads** controls how many NZB jobs run at once.
4. **Maximum download speed** limits combined traffic across all active downloads; set it to `0` for no limit.
5. Enable **Only download during this time window** to pause article retrieval outside the specified local-time window. For example, `22:00` to `07:00` is an overnight window.

For example, the fictional values `4` threads, `8` maximum connections, and `2` simultaneous NZBs allow two jobs to share a server-wide limit of eight connections. Provider limits take precedence; reduce these values if your provider rejects or limits connections.

When an NZB declares segment sizes, the app estimates the required space before queueing and asks for confirmation if available space is insufficient or cannot be checked. Completion and failure notifications can be disabled in **Downloads** settings.

## 5. Use PAR2 repair (optional)

PAR2 recovery requires the external `par2cmdline` tool; it is not built into the app.

1. Download the official [Parchive par2cmdline Windows release](https://github.com/Parchive/par2cmdline/releases/latest).
2. Extract `par2.exe`.
3. In Settings, browse to `par2.exe`, or leave the default if it is on `PATH`.
4. Browse to the executable; the setting is saved automatically. After an NZB download finishes, the app checks only the PAR2 sets downloaded by that NZB; leftover sets from other downloads are not retried.

Recovery files are removed only after PAR2 reports successful verification or repair. If the tool is missing, the set is damaged, or there is not enough recovery data, the app keeps the recovery files and reports a warning. Setting **Verified-file retention (days)** above `0` delays removal of verified PAR2 files; RAR volumes are eligible only after successful extraction. Otherwise the app keeps its existing cleanup behavior.

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| Connection test fails | Verify the host name, port, TLS option, username, and password with your provider. Hover over the red result for details. |
| Downloads are slow or rejected | Lower threads, maximum connections, or simultaneous downloads to meet your provider's limits. |
| RAR drop reports an error | Confirm the archive is readable and not password-protected, and that embedded NZBs are within the size limits. |
| PAR2 files remain | Check that `par2.exe` is available and that the PAR2 set has enough recovery data. Files are intentionally kept when repair cannot be confirmed. |
| Verified files are not cleaned up | Check the retention setting and the Logging category for cleanup errors; due items are retried on app start and hourly while it is running. |
| A file does not open with the play button | The app opens only existing non-`.exe`, non-`.par2` output files. Install an appropriate Windows app for that file type. |

## Privacy note

This manual contains no real NNTP server details or personal paths. All example values are fictitious placeholders. Keep provider credentials out of screenshots, support requests, and shared logs.

## Development and tests

The UI-independent models, settings view model, and downloader services are in `UsenetDownloader.Core`. The unit tests target .NET 8 and use temporary files plus loopback NNTP servers; they do not require a real Usenet account.

Build the Windows x64 app and run the tests from the repository root:

```powershell
dotnet build UsenetDownloader.sln -p:Platform=x64
dotnet test UsenetDownloader.sln -p:Platform=x64
```

Collect line-coverage data with:

```powershell
dotnet test UsenetDownloader.sln -p:Platform=x64 --collect:"XPlat Code Coverage"
```

Coverage reports are written under `tests\UsenetDownloader.Tests\TestResults`.
