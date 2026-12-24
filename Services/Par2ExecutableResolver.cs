namespace UsenetDownloader.Services;

internal static class Par2ExecutableResolver
{
    internal static bool IsAvailable(string? executablePath)
    {
        try
        {
            return Resolve(executablePath) is not null;
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            return false;
        }
    }

    internal static string? Resolve(string? executablePath)
    {
        var configuredPath = executablePath?.Trim() ?? "";
        if (configuredPath.Length == 0)
        {
            return null;
        }

        if (Path.IsPathRooted(configuredPath)
            || configuredPath.Contains(Path.DirectorySeparatorChar)
            || configuredPath.Contains(Path.AltDirectorySeparatorChar))
        {
            var path = Path.IsPathRooted(configuredPath)
                ? configuredPath
                : Path.Combine(AppContext.BaseDirectory, configuredPath);
            return File.Exists(path) ? Path.GetFullPath(path) : null;
        }

        var appLocalPath = Path.Combine(AppContext.BaseDirectory, configuredPath);
        if (File.Exists(appLocalPath))
        {
            return appLocalPath;
        }

        var workingDirectoryPath = Path.Combine(Environment.CurrentDirectory, configuredPath);
        if (File.Exists(workingDirectoryPath))
        {
            return Path.GetFullPath(workingDirectoryPath);
        }

        var searchPath = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(searchPath))
        {
            return null;
        }

        foreach (var directory in searchPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmedDirectory = directory.Trim().Trim('"');
            if (trimmedDirectory.Length == 0)
            {
                continue;
            }

            var candidate = Path.Combine(trimmedDirectory, configuredPath);
            if (File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        return null;
    }
}
