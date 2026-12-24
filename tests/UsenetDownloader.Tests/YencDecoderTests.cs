using UsenetDownloader.Services;

namespace UsenetDownloader.Tests;

public sealed class YencDecoderTests
{
    [Fact]
    public void Decode_ReturnsPayloadAndSinglePartMetadata()
    {
        var payload = new byte[] { 1, 2, 3 };
        var lines = YencTestData.CreateArticleLines(payload, "sample.bin");

        var article = YencDecoder.Decode(lines);

        Assert.Equal(payload, article.Payload);
        Assert.Equal(payload.Length, article.Metadata.FileSize);
        Assert.Null(article.Metadata.PartNumber);
        Assert.Null(article.Metadata.PartBegin);
    }

    [Fact]
    public void Decode_UnescapesReservedYencOctets()
    {
        var payload = new byte[] { 0, 9, 10, 13, 19, 61, 255 };
        var lines = YencTestData.CreateArticleLines(payload, "escaped.bin");

        var article = YencDecoder.Decode(lines);

        Assert.Equal(payload, article.Payload);
    }

    [Fact]
    public void Decode_ValidatesMultipartMetadataAndChecksum()
    {
        var payload = new byte[] { 1, 2, 3 };
        var lines = YencTestData.CreateArticleLines(
            payload,
            "part.bin",
            fileSize: 6,
            partNumber: 1,
            totalParts: 2,
            partBegin: 1,
            partEnd: 3);

        var article = YencDecoder.Decode(lines);

        Assert.Equal(payload, article.Payload);
        Assert.Equal(6, article.Metadata.FileSize);
        Assert.Equal(1, article.Metadata.PartNumber);
        Assert.Equal(2, article.Metadata.TotalParts);
        Assert.Equal(1, article.Metadata.PartBegin);
        Assert.Equal(3, article.Metadata.PartEnd);
    }

    [Theory]
    [InlineData("not yEnc data")]
    [InlineData("=ybegin line=128 size=1 name=x|A")]
    public void Decode_RejectsArticlesWithoutCompletePayload(string article)
    {
        var lines = article.Split('|');
        Assert.Throws<InvalidDataException>(() => YencDecoder.Decode(lines));
    }

    [Theory]
    [InlineData("=ybegin line=128 name=x")]
    [InlineData("=ybegin line=128 size=0 name=x")]
    [InlineData("=ybegin line=128 size=abc name=x")]
    public void Decode_RejectsInvalidFileSize(string beginLine)
    {
        var lines = new[] { beginLine, "A", "=yend size=1" };

        Assert.Throws<InvalidDataException>(() => YencDecoder.Decode(lines));
    }

    [Fact]
    public void Decode_RejectsPayloadSizeMismatch()
    {
        var lines = new[] { "=ybegin line=128 size=2 name=x", "+", "=yend size=2" };

        Assert.Throws<InvalidDataException>(() => YencDecoder.Decode(lines));
    }

    [Fact]
    public void Decode_RejectsBadChecksum()
    {
        var lines = new[] { "=ybegin line=128 size=1 name=x", "+", "=yend size=1 crc32=00000000" };

        var exception = Assert.Throws<InvalidDataException>(() => YencDecoder.Decode(lines));

        Assert.Contains("checksum", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Decode_RejectsIncompleteEscapeSequence()
    {
        var lines = new[] { "=ybegin line=128 size=1 name=x", "=", "=yend size=0" };

        Assert.Throws<InvalidDataException>(() => YencDecoder.Decode(lines));
    }

    [Theory]
    [InlineData("=ybegin line=128 size=1 part=1 name=x", "=ypart begin=1 end=1")]
    [InlineData("=ybegin line=128 size=1 part=0 total=1 name=x", "=ypart begin=1 end=1")]
    [InlineData("=ybegin line=128 size=1 part=2 total=1 name=x", "=ypart begin=1 end=1")]
    [InlineData("=ybegin line=128 size=1 part=1 total=1 name=x", "=ypart begin=2 end=1")]
    [InlineData("=ybegin line=128 size=1 part=1 total=1 name=x", "=ypart begin=1 end=2")]
    public void Decode_RejectsInvalidMultipartBoundaries(string beginLine, string partLine)
    {
        var lines = new[] { beginLine, partLine, "+", "=yend size=1" };

        Assert.Throws<InvalidDataException>(() => YencDecoder.Decode(lines));
    }
}
