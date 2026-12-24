using UsenetDownloader.Services;

namespace UsenetDownloader.Tests;

public sealed class NzbParserTests
{
    [Fact]
    public async Task ParseAsync_SortsSegmentsAndNormalizesMessageIds()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "queue.nzb");
        await File.WriteAllTextAsync(path, """
            <?xml version="1.0"?>
            <nzb xmlns="http://www.newzbin.com/DTD/2003/nzb">
              <file subject="&quot;video.mkv&quot;" date="0" poster="test">
                <segments>
                  <segment number="2"> &lt;two@example&gt; </segment>
                  <segment number="1">one@example</segment>
                </segments>
              </file>
            </nzb>
            """);

        var files = await NzbParser.ParseAsync(path);

        var file = Assert.Single(files);
        Assert.Equal("video.mkv", file.Name);
        Assert.Collection(
            file.Segments,
            segment =>
            {
                Assert.Equal(1, segment.Number);
                Assert.Equal("<one@example>", segment.MessageId);
            },
            segment =>
            {
                Assert.Equal(2, segment.Number);
                Assert.Equal("<two@example>", segment.MessageId);
            });
    }

    [Fact]
    public async Task ParseAsync_UsesSafeFallbackNameAndSkipsFilesWithoutSegments()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "batch.nzb");
        await File.WriteAllTextAsync(path, """
            <nzb>
              <file subject='"no filename here"'><segments /></file>
              <file subject='"../secret.bin"'>
                <segments><segment number="1">id@example</segment></segments>
              </file>
            </nzb>
            """);

        var files = await NzbParser.ParseAsync(path);

        Assert.Equal("secret.bin", Assert.Single(files).Name);
    }

    [Theory]
    [InlineData("""<nzb><file><segments><segment number="0">id</segment></segments></file></nzb>""")]
    [InlineData("""<nzb><file><segments><segment number="-1">id</segment></segments></file></nzb>""")]
    [InlineData("""<nzb><file><segments><segment number="x">id</segment></segments></file></nzb>""")]
    [InlineData("""<nzb><file><segments><segment number="1">  </segment></segments></file></nzb>""")]
    [InlineData("""<nzb><file><segments><segment number="1">&lt;bad id&gt;value</segment></segments></file></nzb>""")]
    [InlineData("""<nzb><file><segments><segment number="1" bytes="0">id</segment></segments></file></nzb>""")]
    [InlineData("""<nzb><file><segments><segment number="1" bytes="invalid">id</segment></segments></file></nzb>""")]
    public async Task ParseAsync_RejectsInvalidSegment(string xml)
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "invalid.nzb");
        await File.WriteAllTextAsync(path, xml);

        await Assert.ThrowsAsync<InvalidDataException>(() => NzbParser.ParseAsync(path));
    }

    [Fact]
    public async Task ParseAsync_RejectsDuplicateSegmentNumbers()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "duplicate.nzb");
        await File.WriteAllTextAsync(path, """
            <nzb><file><segments>
              <segment number="1">one</segment>
              <segment number="1">two</segment>
            </segments></file></nzb>
            """);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => NzbParser.ParseAsync(path));

        Assert.Contains("duplicate", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ParseAsync_RejectsDocumentsWithoutUsenetSegments()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "empty.nzb");
        await File.WriteAllTextAsync(path, "<nzb><file><segments /></file></nzb>");

        await Assert.ThrowsAsync<InvalidDataException>(() => NzbParser.ParseAsync(path));
    }

    [Fact]
    public async Task ParseAsync_PropagatesCancellation()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "cancel.nzb");
        await File.WriteAllTextAsync(path, "<nzb />");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => NzbParser.ParseAsync(path, cancellation.Token));
    }
}
