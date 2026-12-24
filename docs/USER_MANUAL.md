# Usenet Downloader

**English** | [Nederlands](USER_MANUAL.nl.md)

### Windows x64 user manual

Download the latest [single-file Windows x64 release](https://github.com/ebrprive-lgtm/UsenetDownloader/releases/latest).

> **Example data only:** Every server, username, path, and download name shown in this guide is fictional. `news.example.net` is a reserved example domain. Replace the examples in the app with details from your own provider; do not copy them as real connection settings.

![Illustration of the main Usenet Downloader window with fictional downloads](images/main-window.svg)

## What the app does

Usenet Downloader reads NZB files, retrieves their articles over NNTP, and assembles the output files in your chosen folder. You can queue several NZBs at once, limit connections to your provider, cancel active work, and optionally use PAR2 to verify or repair downloaded files.

| Capability | What to expect |
| --- | --- |
| Add NZBs | Browse for one or more `.nzb` files, or drag NZB files onto the app. |
| Import from RAR | Drop a `.rar` archive to queue any `.nzb` entries inside it. Other archive contents are ignored. |
| Track downloads | Each queued NZB has its own status and progress card; cards and their logs persist between sessions. |
| Control transfers | Cancel an active download, retry a failed download, limit bandwidth, or schedule a local-time download window. |
| Check disk space | Estimate selected NZB sizes and ask before queueing if the destination may not have enough free space. |
| Get notified | Show a Windows notification when a download completes or fails, with an action to open the download folder. |
| Extract downloaded RARs | Try passwords from Settings in order, then open the archive with the default app if none work. |
| Recover files | Optionally configure `par2.exe` to verify and repair PAR2 sets. |

## 1. Configure your NNTP server

1. Open **Settings** with the gear button in the main window. Settings open in a separate window.
2. Enter your provider's server name, port, TLS choice, and optional login.
3. Choose a download folder.
4. Set the connection limits to values supported by your provider.
5. Select **Test connection**. A successful result appears in green; a failure appears in red. Hover over the result to see the full reason.
Settings are saved automatically as you edit them. Use **Close** in the top-right corner when you are done.
The **Add NZB** button is enabled only after the current server settings pass **Test connection**. Changing the server name, port, TLS, username, or password requires another successful test.

Settings use a two-column layout: choose **Usenet server**, **Downloads**, **Archive extraction**, **PAR2 recovery**, or **Logging** from the category list on the left.
The **Logging** category shows NZB reading, file-phase changes, download outcomes, PAR2 checks, RAR extraction/password-attempt outcomes, and connection-test stages/errors for the current app session. It does not log every article or progress percentage. Password values are never logged. Use **Clear** or **Copy**; the in-memory log keeps up to 500 recent entries. Each download card also has its own persistent log of the latest 200 events; clearing the session log does not clear card logs.

The illustration below uses made-up values. A common configuration pattern is TLS on port `563`, but providers differ; follow your provider's instructions.

![Illustration of Settings with fictional NNTP values](images/settings-window.svg)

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
| **Maximum download speed** | Shared bandwidth limit in KB/s; `0` means unlimited. |
| **Download schedule** | Optional local-time window; overnight windows are supported. No new article requests start outside the window; in-flight requests finish before waiting. |
| **Desktop notifications** | Show a Windows notification when a download completes or fails. |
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
- Dropping an NZB whose source path is already queued or completed does not create a duplicate download; the app reports that it was skipped.
- Drop a `.rar` archive to find and queue its embedded `.nzb` files. The archive itself and all non-NZB entries are ignored.
- NZBs inside a RAR are extracted to temporary staging folders and removed after their download finishes, is cancelled, or fails.
- To keep archive extraction bounded, each embedded NZB is limited to 32 MiB and all embedded NZBs together are limited to 128 MiB per archive. Malformed, encrypted, or oversized archives report an import error.

The empty queue shows a reminder in the center of the download area. If the Usenet server or PAR2 executable is missing, it identifies the missing setting and provides an **Open Settings** button. Adding NZBs is blocked until a Usenet server is configured; a missing PAR2 executable is reported, but downloads can still be queued without PAR2 repair. New queue entries appear above older entries.

## 3. Monitor and control the queue

![Illustration of success, active, and failed download cards using fictional filenames](images/main-window.svg)

- **Progress bar and status** show the current activity for each NZB.
- **Transfer metrics** show the current speed, elapsed time, and an estimated remaining time when enough article-size information is available.
- The current app version is shown in small text at the bottom-right of the window.
- When GitHub has a newer stable release, a download link appears immediately to the left of the version. An internet connection is needed to check for updates.
- **Green card** means the download completed. **Red card** means it failed or was cancelled. Active cards keep the neutral background.
- **Warning text** appears in small text on the card, including when warnings occurred before a later failure. Hover over the summary for its full text when it is truncated.
- Select **Log** on a card to open its wide, resizable event window. Use **Copy** to copy the log; its window location and size are remembered between sessions.
- Select **Pause** or **Resume** on an active card to temporarily stop or continue article requests. An article already in progress may finish before the pause takes effect.
- Use the **up** and **down** buttons on queued cards to change which job starts next.
- Select the **X** on an active card to cancel it. Cancellation stops that download; it does not delete files already written.
- Select **Retry** on a failed or cancelled card, or on a warning card with unavailable articles, to try again with the current settings. Successfully downloaded article segments are saved and reused; completed output files are not downloaded or assembled again. Temporary NNTP/network failures receive a bounded number of automatic retries.
- If yEnc metadata permits it, the app can still assemble a partial output while articles are missing. A retry updates that app-generated partial file in place; if the file was changed outside the app, the existing file is preserved and a new output name is chosen.
- Select the **X** on a finished card to remove the card and its saved log. It does not delete the downloaded output.
- Select **Clear history** to remove all finished, failed, and cancelled cards and their logs. Downloaded output files are left untouched.
- Select the **play** button to open the first available output using its Windows file association. Executable (`.exe`) and PAR2 files are not opened. For a downloaded `.rar`, the app tries each Archive password in Settings, extracts to a new folder beside the archive named after the original NZB filename (without its extension), and opens that folder. If extraction fails with every password, it opens the RAR with the default Windows app. After successfully opening an output from a successful download, the app removes that NZB's downloaded RAR parts and PAR/PAR2 files.
- Select the **folder** button beside **Add NZB** to open the configured download folder.
- Select the **gear** button to open Settings.
- Drag the blank area beside the app name to move the window; double-click it to switch between full screen and windowed mode.
- Select the **Close** button beside Settings to exit the app.

Download cards and their logs are saved between app sessions. Completed, cancelled, and failed cards return with their last status. A download that was active when the app closed returns as interrupted with a **Retry** option; it does not resume automatically, but retrying reuses saved article segments. The queue order is persisted.

## 4. Tune download concurrency

Use the connection controls in Settings to balance speed with your provider's limits:

1. **Threads per download** controls parallel article retrieval for each NZB.
2. **Maximum server connections** is the total NNTP connection limit shared by all active NZBs.
3. **Simultaneous downloads** controls how many NZB jobs run at once.
4. **Maximum download speed** limits combined traffic across all active downloads; set it to `0` for no limit.
5. Enable **Only download during this time window** to pause article retrieval outside the specified local-time window. For example, `22:00` to `07:00` is an overnight window.

For example, the fictional values `4` threads, `8` maximum connections, and `2` simultaneous NZBs allow two jobs to share a server-wide limit of eight connections. Queued jobs start in the order shown; use the up/down buttons to reprioritize them. Provider limits take precedence; reduce these values if your provider rejects or limits connections.

When an NZB declares segment sizes, the app estimates the required space before queueing and asks for confirmation if available space is insufficient or cannot be checked. Completion and failure notifications can be disabled in **Downloads** settings.

## 5. Use PAR2 repair (optional)

PAR2 recovery requires the external `par2cmdline` tool; it is not built into the app.

1. Download the official [Parchive par2cmdline Windows release](https://github.com/Parchive/par2cmdline/releases/latest).
2. Extract `par2.exe`.
3. In Settings, browse to `par2.exe`, or leave the default if it is on `PATH`.
4. Browse to the executable; the setting is saved automatically. After an NZB download finishes, the app checks only the PAR2 sets downloaded by that NZB; leftover sets from other downloads are not retried.

Recovery files are removed only after PAR2 reports successful verification or repair. If the tool is missing, the set is damaged, or there is not enough recovery data, the app keeps the recovery files and reports a warning. Opening an output from a successful download removes that download's remaining RAR/PAR files.

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| Connection test fails | Verify the host name, port, TLS option, username, and password with your provider. Hover over the red result for details. |
| Downloads are slow or rejected | Lower threads, maximum connections, or simultaneous downloads to meet your provider's limits. |
| RAR drop reports an error | Confirm the archive is readable and not password-protected, and that embedded NZBs are within the size limits. |
| PAR2 files remain | Check that `par2.exe` is available and that the PAR2 set has enough recovery data. Files are intentionally kept when repair cannot be confirmed. |
| A file does not open with the play button | The app opens only existing non-`.exe`, non-`.par2` output files. Install an appropriate Windows app for that file type. |

## Privacy note

This manual contains no real NNTP server details or personal paths. All example values are fictitious placeholders. Keep provider credentials out of screenshots, support requests, and shared logs.
