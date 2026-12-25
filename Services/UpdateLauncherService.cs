using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace UsenetDownloader.Services;

public sealed class UpdateLauncherService
{
    private const string ExecutableName = "UsenetDownloader.exe";
    private readonly string _updatesRoot;

    public UpdateLauncherService()
        : this(UpdateStoragePath.GetUpdatesRoot())
    {
    }

    internal UpdateLauncherService(string updatesRoot)
    {
        _updatesRoot = updatesRoot;
    }

    internal string? FindNewerCachedExecutable(Version currentVersion)
    {
        if (!Directory.Exists(_updatesRoot))
        {
            return null;
        }

        var candidates = new List<(Version Version, string Path)>();
        foreach (var versionDirectory in Directory.EnumerateDirectories(_updatesRoot))
        {
            if (!Version.TryParse(Path.GetFileName(versionDirectory), out var version)
                || version <= currentVersion)
            {
                continue;
            }

            foreach (var stagingDirectory in Directory.EnumerateDirectories(versionDirectory))
            {
                var executablePath = Path.Combine(stagingDirectory, ExecutableName);
                if (File.Exists(executablePath))
                {
                    candidates.Add((version, executablePath));
                }
            }
        }

        return candidates
            .OrderByDescending(candidate => candidate.Version)
            .ThenByDescending(candidate => File.GetLastWriteTimeUtc(candidate.Path))
            .Select(candidate => candidate.Path)
            .FirstOrDefault();
    }

    public bool TryLaunchNewerCachedUpdate(Version currentVersion)
    {
        var executablePath = FindNewerCachedExecutable(currentVersion);
        if (executablePath is null)
        {
            return false;
        }

        LaunchUpdatedExecutableAsync(executablePath).GetAwaiter().GetResult();
        return true;
    }

    public async Task LaunchUpdatedExecutableAsync(
        string executablePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        if (!File.Exists(executablePath))
        {
            throw new FileNotFoundException("The downloaded update executable was not found.", executablePath);
        }

        var fullExecutablePath = Path.GetFullPath(executablePath);
        StartThroughWindowsShell(fullExecutablePath);

        var timeout = Stopwatch.StartNew();
        while (timeout.Elapsed < TimeSpan.FromSeconds(15))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var process = FindRunningExecutable(fullExecutablePath);
            if (process is not null)
            {
                try
                {
                    if (await Task.Run(
                        () => process.WaitForInputIdle(1_000),
                        cancellationToken).ConfigureAwait(false))
                    {
                        process.Dispose();
                        return;
                    }
                }
                catch (InvalidOperationException)
                {
                }

                process.Dispose();
            }

            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }

        throw new TimeoutException("The updated application did not create its window in time.");
    }

    private static void StartThroughWindowsShell(string executablePath)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("The update launcher requires Windows.");
        }

        var shellType = Type.GetTypeFromProgID("Shell.Application")
            ?? throw new InvalidOperationException("Windows shell automation is not available.");
        var shell = Activator.CreateInstance(shellType)
            ?? throw new InvalidOperationException("Windows shell automation could not be started.");
        try
        {
            shellType.InvokeMember(
                "ShellExecute",
                BindingFlags.InvokeMethod,
                binder: null,
                target: shell,
                args:
                [
                    Path.GetFullPath(executablePath),
                    string.Empty,
                    Environment.CurrentDirectory,
                    "open",
                    1
                ]);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
        finally
        {
            Marshal.FinalReleaseComObject(shell);
        }
    }

    private static Process? FindRunningExecutable(string executablePath)
    {
        var expectedPath = Path.GetFullPath(executablePath);
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executablePath)))
        {
            try
            {
                var actualPath = process.MainModule?.FileName;
                if (actualPath is not null
                    && string.Equals(
                        Path.GetFullPath(actualPath),
                        expectedPath,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return process;
                }
            }
            catch (Win32Exception)
            {
            }
            catch (InvalidOperationException)
            {
            }

            process.Dispose();
        }

        return null;
    }
}
