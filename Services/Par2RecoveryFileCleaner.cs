using System.Text.RegularExpressions;

namespace UsenetDownloader.Services;

internal static class Par2RecoveryFileCleaner
{
    private static readonly byte[] PacketMagic = "PAR2\0PKT"u8.ToArray();
    private static readonly Regex RecoveryVolumeName = new(
        @"\.vol\d+\+\d+\.par2$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static bool IsRecoveryVolume(string path) =>
        RecoveryVolumeName.IsMatch(Path.GetFileName(path));

    internal static string? DeleteRecoverySetFiles(string directory, string indexFile)
    {
        var (filesToDelete, warning) = GetRecoverySetFiles(directory, indexFile);
        if (warning is not null)
        {
            return warning;
        }

        var failures = new List<string>();
        foreach (var path in filesToDelete)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                failures.Add($"{Path.GetFileName(path)} ({exception.Message})");
            }
        }

        return failures.Count == 0
            ? null
            : string.Join(", ", failures);
    }

    internal static (IReadOnlyList<string> Files, string? Warning) GetRecoverySetFiles(
        string directory,
        string indexFile)
    {
        byte[]? setId;
        try
        {
            setId = ReadSetId(indexFile);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return ([], $"repair succeeded, but the PAR2 set could not be identified for safe cleanup: {exception.Message}");
        }

        if (setId is null)
        {
            return ([], "repair succeeded, but the PAR2 set could not be identified for safe cleanup; files were kept.");
        }

        var filesToDelete = new List<string>();
        try
        {
            foreach (var path in Directory.EnumerateFiles(directory, "*.par2", SearchOption.TopDirectoryOnly))
            {
                var candidateSetId = ReadSetId(path);
                if (candidateSetId is not null && candidateSetId.AsSpan().SequenceEqual(setId))
                {
                    filesToDelete.Add(path);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return ([], $"repair succeeded, but recovery files could not be safely enumerated: {exception.Message}");
        }

        if (!filesToDelete.Contains(indexFile, StringComparer.OrdinalIgnoreCase))
        {
            return ([], "repair succeeded, but the index file was not included in the matching PAR2 set; files were kept.");
        }

        return (filesToDelete, null);
    }

    private static byte[]? ReadSetId(string path)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            PacketMagic.Length + 40,
            FileOptions.SequentialScan);
        Span<byte> header = stackalloc byte[48];
        var bytesRead = 0;
        while (bytesRead < header.Length)
        {
            var read = stream.Read(header[bytesRead..]);
            if (read == 0)
            {
                return null;
            }

            bytesRead += read;
        }

        if (!header[..PacketMagic.Length].SequenceEqual(PacketMagic))
        {
            return null;
        }

        var packetLength = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(header.Slice(8, 8));
        if (packetLength < 64 || packetLength > (ulong)stream.Length)
        {
            return null;
        }

        return header.Slice(32, 16).ToArray();
    }
}
