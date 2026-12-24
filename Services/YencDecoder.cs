using UsenetDownloader.Models;

namespace UsenetDownloader.Services;

internal static class YencDecoder
{
    internal static YencArticle Decode(IReadOnlyList<string> lines)
    {
        var begin = -1;
        var end = -1;
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].StartsWith("=ybegin ", StringComparison.Ordinal))
            {
                begin = i;
            }
            else if (begin >= 0 && lines[i].StartsWith("=yend ", StringComparison.Ordinal))
            {
                end = i;
                break;
            }
        }

        if (begin < 0 || end < 0)
        {
            throw new InvalidDataException("The downloaded article does not contain a complete yEnc payload.");
        }

        var beginLine = lines[begin];
        if (!TryGetYencValue(beginLine, "size", out var fileSizeText)
            || !long.TryParse(fileSizeText, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var fileSize)
            || fileSize < 1)
        {
            throw new InvalidDataException("The yEnc article contains an invalid file size.");
        }

        var hasPartNumber = TryGetYencValue(beginLine, "part", out var partNumberText);
        var hasTotalParts = TryGetYencValue(beginLine, "total", out var totalPartsText);
        int? partNumber = null;
        int? totalParts = null;
        if (hasPartNumber != hasTotalParts
            || (hasPartNumber
                && (!int.TryParse(partNumberText, System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out var parsedPartNumber)
                    || !int.TryParse(totalPartsText, System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out var parsedTotalParts)
                    || parsedPartNumber < 1
                    || parsedTotalParts < parsedPartNumber)))
        {
            throw new InvalidDataException("The yEnc article contains invalid multipart metadata.");
        }

        if (hasPartNumber)
        {
            partNumber = int.Parse(partNumberText, System.Globalization.CultureInfo.InvariantCulture);
            totalParts = int.Parse(totalPartsText, System.Globalization.CultureInfo.InvariantCulture);
        }

        long? partBegin = null;
        long? partEnd = null;
        var partLine = lines.Skip(begin + 1).Take(end - begin - 1)
            .FirstOrDefault(line => line.StartsWith("=ypart ", StringComparison.Ordinal));
        if (partLine is not null)
        {
            if (!TryGetYencValue(partLine, "begin", out var partBeginText)
                || !long.TryParse(partBeginText, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsedPartBegin)
                || !TryGetYencValue(partLine, "end", out var partEndText)
                || !long.TryParse(partEndText, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsedPartEnd)
                || parsedPartBegin < 1
                || parsedPartEnd < parsedPartBegin
                || parsedPartEnd > fileSize)
            {
                throw new InvalidDataException("The yEnc article contains invalid part boundaries.");
            }

            partBegin = parsedPartBegin;
            partEnd = parsedPartEnd;
        }

        if (hasPartNumber != (partBegin.HasValue && partEnd.HasValue))
        {
            throw new InvalidDataException("The yEnc article is missing multipart boundary metadata.");
        }

        using var decoded = new MemoryStream();
        var escaped = false;
        for (var lineIndex = begin + 1; lineIndex < end; lineIndex++)
        {
            var line = lines[lineIndex];
            if (line.StartsWith("=ypart ", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var character in line)
            {
                var value = (byte)character;
                if (escaped)
                {
                    decoded.WriteByte(unchecked((byte)(value - 64 - 42)));
                    escaped = false;
                }
                else if (value == (byte)'=')
                {
                    escaped = true;
                }
                else
                {
                    decoded.WriteByte(unchecked((byte)(value - 42)));
                }
            }
        }

        if (escaped)
        {
            throw new InvalidDataException("The yEnc payload ends with an incomplete escape sequence.");
        }

        var payload = decoded.ToArray();
        var endLine = lines[end];
        if (!TryGetYencValue(endLine, "size", out var sizeText)
            || !long.TryParse(sizeText, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var expectedSize)
            || expectedSize != payload.LongLength
            || (partBegin.HasValue && payload.LongLength != partEnd - partBegin + 1))
        {
            throw new InvalidDataException("The yEnc segment size does not match its article metadata.");
        }

        var hasPartChecksum = TryGetYencValue(endLine, "pcrc32", out var partChecksum);
        var hasWholeChecksum = TryGetYencValue(endLine, "crc32", out var wholeChecksum);
        if (hasPartChecksum || (!hasPartNumber && hasWholeChecksum))
        {
            var checksumText = hasPartChecksum ? partChecksum : wholeChecksum;
            if (!uint.TryParse(checksumText, System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out var expectedChecksum)
                || ComputeCrc32(payload) != expectedChecksum)
            {
                throw new InvalidDataException("The yEnc segment failed its CRC-32 checksum.");
            }
        }

        return new YencArticle(
            payload,
            new YencArticleMetadata(fileSize, partNumber, totalParts, partBegin, partEnd));
    }

    private static bool TryGetYencValue(string line, string key, out string value)
    {
        var prefix = $"{key}=";
        foreach (var token in line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.StartsWith(prefix, StringComparison.Ordinal))
            {
                value = token[prefix.Length..];
                return true;
            }
        }

        value = "";
        return false;
    }

    private static uint ComputeCrc32(IEnumerable<byte> bytes)
    {
        var crc = uint.MaxValue;
        foreach (var value in bytes)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) == 0 ? crc >> 1 : (crc >> 1) ^ 0xEDB88320;
            }
        }

        return ~crc;
    }
}
