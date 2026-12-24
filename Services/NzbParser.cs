using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using UsenetDownloader.Models;

namespace UsenetDownloader.Services;

public static class NzbParser
{
    public static async Task<IReadOnlyList<NzbFile>> ParseAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
        var document = await XDocument.LoadAsync(input, LoadOptions.None, cancellationToken);
        var root = document.Root ?? throw new InvalidDataException("The NZB file has no document element.");
        var ns = root.Name.Namespace;
        var files = new List<NzbFile>();
        var fileIndex = 0;

        foreach (var fileElement in root.Elements(ns + "file"))
        {
            fileIndex++;
            var segments = fileElement
                .Element(ns + "segments")?
                .Elements(ns + "segment")
                .Select(element => ParseSegment(element))
                .OrderBy(segment => segment.Number)
                .ToArray() ?? [];
            if (segments.Length == 0)
            {
                continue;
            }

            if (segments.Select(segment => segment.Number).Distinct().Count() != segments.Length)
            {
                throw new InvalidDataException("The NZB file contains duplicate segment numbers.");
            }

            var subject = (string?)fileElement.Attribute("subject") ?? "";
            files.Add(new NzbFile(ExtractFileName(subject, path, fileIndex), segments));
        }

        if (files.Count == 0)
        {
            throw new InvalidDataException("The NZB file does not contain any Usenet article segments.");
        }

        return files;
    }

    private static NzbSegment ParseSegment(XElement element)
    {
        var numberText = (string?)element.Attribute("number");
        var id = (string?)element;
        if (!int.TryParse(numberText, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            || number < 1
            || string.IsNullOrWhiteSpace(id))
        {
            throw new InvalidDataException("The NZB file contains an invalid article segment.");
        }

        var bytesText = (string?)element.Attribute("bytes");
        long? estimatedBytes = null;
        if (bytesText is not null)
        {
            if (!long.TryParse(bytesText, NumberStyles.None, CultureInfo.InvariantCulture, out var bytes)
                || bytes < 1)
            {
                throw new InvalidDataException("The NZB file contains an invalid segment size.");
            }

            estimatedBytes = bytes;
        }

        var messageId = id.Trim().Trim('<', '>');
        if (messageId.Length == 0
            || messageId.Any(character => char.IsWhiteSpace(character)
                || char.IsControl(character)
                || character is '<' or '>'))
        {
            throw new InvalidDataException("The NZB file contains an invalid article message ID.");
        }

        return new NzbSegment(number, $"<{messageId}>", estimatedBytes);
    }

    private static string ExtractFileName(string subject, string nzbPath, int index)
    {
        var firstQuote = subject.IndexOf('"');
        var lastQuote = subject.LastIndexOf('"');
        var candidate = firstQuote >= 0 && lastQuote > firstQuote
            ? subject[(firstQuote + 1)..lastQuote]
            : "";
        var fileName = Path.GetFileName(candidate.Trim());
        return string.IsNullOrWhiteSpace(fileName)
            ? $"{Path.GetFileNameWithoutExtension(nzbPath)}_{index:D3}.bin"
            : fileName;
    }
}
