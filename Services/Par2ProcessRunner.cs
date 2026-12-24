using System.Diagnostics;
using System.Text;

namespace UsenetDownloader.Services;

internal static class Par2ProcessRunner
{
    internal static async Task<Par2ProcessResult> RunRepairAsync(
        string executable,
        string indexFile,
        string workingDirectory,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        startInfo.ArgumentList.Add("r");
        startInfo.ArgumentList.Add(Path.GetFullPath(indexFile));

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException("Could not start the configured PAR2 executable.");
        }

        var standardOutputTask = process.StandardOutput.ReadToEndAsync();
        var standardErrorTask = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                }
            }

            await process.WaitForExitAsync();
            await Task.WhenAll(standardOutputTask, standardErrorTask);
            throw;
        }

        var output = await standardOutputTask;
        var error = await standardErrorTask;
        return new Par2ProcessResult(process.ExitCode, FormatOutput(error, output));
    }

    private static string FormatOutput(string standardError, string standardOutput)
    {
        var details = string.Join(
            Environment.NewLine,
            new[] { standardError.Trim(), standardOutput.Trim() }
                .Where(text => text.Length > 0));
        const int maximumDetailsLength = 2000;
        return details.Length <= maximumDetailsLength
            ? details
            : details[^maximumDetailsLength..];
    }

    internal sealed record Par2ProcessResult(int ExitCode, string Details);
}
