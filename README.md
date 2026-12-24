# Usenet Downloader

A Windows desktop NZB downloader built with C#, WinUI 3, and MVVM.

## User manual

See the [Usenet Downloader user manual](docs/USER_MANUAL.md) for setup, importing NZBs, managing downloads, and PAR2 recovery.

## Build and run

Open `UsenetDownloader.csproj` in Visual Studio with the Windows App SDK workload, or run:

```powershell
dotnet build
dotnet run
```

### Debug in VS Code

Install the **WinApp** VS Code extension (`Microsoft-WinAppCLI.winapp`) and the **C# Dev Kit**. Open this repository folder, select **UsenetDownloader (WinApp)** in Run and Debug, and press **F5**. The build task builds the x64 app; the WinApp debugger launches it with package identity and attaches the C# debugger. Do not use a plain `dotnet` launch configuration for this app: starting the DLL directly bypasses WinUI package activation and can fail with `REGDB_E_CLASSNOTREG`.

## Use

1. Open Settings with the gear button. Enter your NNTP server name, port, and optional username/password. Enable TLS when required by your provider (commonly port 563 with TLS, or port 119 without TLS).
2. Choose an output folder and set the per-download thread count, total server connection limit, and simultaneous NZB limit.
3. Test the server connection, save settings, then drop `.nzb` files onto the window or use **Add NZB**. Dropping a `.rar` archive queues any `.nzb` files it contains; other archive contents are ignored.
4. Use the X button to cancel an active download or remove a finished row. The play button opens the first available downloaded file with its associated app; `.exe` files are never launched. The folder button beside **Add NZB** opens the configured download directory.

Connection tests time out after 15 seconds and report a failure instead of remaining busy indefinitely.

Settings are stored under the current user's local application data. The server password is stored separately in the Windows Password Vault. NZB article payloads are retrieved over NNTP, decoded from yEnc, and written in segment order; existing output files are not overwritten.

The configured maximum server connections is shared across all active downloads, while the per-download thread setting limits the worker count for each NZB.

NZBs extracted from RAR files are staged temporarily and removed after their downloads finish. To guard against oversized archive contents, each embedded NZB is limited to 32 MiB and the total extracted NZB data per archive to 128 MiB.

The main window and the separate Settings window each restore their last window size and screen position.

### PAR2 recovery

PAR2 sets are checked and repaired after an NZB finishes. If an NNTP article is unavailable or has an invalid yEnc payload, the app keeps the available parts in their original file offsets so the PAR2 tool can restore the missing data. Download the official [Parchive par2cmdline Windows release](https://github.com/Parchive/par2cmdline/releases/latest), extract `par2.exe`, then select it in Settings (or leave `par2.exe` to use an executable found on `PATH`). A PAR2 set's files are removed only after `par2cmdline` reports successful verification or repair; missing tools, insufficient recovery data, and failed repairs leave the PAR2 files in place.
