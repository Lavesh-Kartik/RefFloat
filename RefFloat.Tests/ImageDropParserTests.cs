using RefFloat.Services;

namespace RefFloat.Tests;

public sealed class ImageDropParserTests
{
    [Fact]
    public void ExtractCandidatesFromHtml_DecodesEntitiesAndCapturesReferer()
    {
        const string cfHtml = """
            Version:0.9
            StartHTML:00000097
            EndHTML:00000300
            SourceURL:https://www.pinterest.com/pin/12345/
            <html><body><!--StartFragment--><img alt="pose" src="https://i.pinimg.com/736x/ab/cd/ef.webp?w=736&amp;auto=format"><!--EndFragment--></body></html>
            """;

        IReadOnlyList<DropCandidate> candidates = ImageDropParser.ExtractCandidatesFromHtml(cfHtml);

        Assert.Single(candidates);
        Assert.Equal(DropCandidateKind.RemoteUrl, candidates[0].Kind);
        Assert.Equal("https://i.pinimg.com/736x/ab/cd/ef.webp?w=736&auto=format", candidates[0].Value);
        Assert.Equal("https://www.pinterest.com/pin/12345/", candidates[0].Referer);
    }

    [Fact]
    public void ExtractCandidatesFromHtml_ResolvesRelativeUrlAgainstSourceUrl()
    {
        const string cfHtml = """
            SourceURL:https://example.org/gallery/page.html
            <html><body><img src="/assets/study.png"></body></html>
            """;

        IReadOnlyList<DropCandidate> candidates = ImageDropParser.ExtractCandidatesFromHtml(cfHtml);

        Assert.Single(candidates);
        Assert.Equal("https://example.org/assets/study.png", candidates[0].Value);
    }

    [Fact]
    public void ExtractCandidatesFromHtml_ParsesDataUriAndTryDecodeDataUriSucceeds()
    {
        byte[] sampleBytes = [137, 80, 78, 71, 13, 10, 26, 10];
        string b64 = Convert.ToBase64String(sampleBytes);
        string cfHtml = $"""
            <html><body><img src="data:image/png;base64,{b64}"></body></html>
            """;

        IReadOnlyList<DropCandidate> candidates = ImageDropParser.ExtractCandidatesFromHtml(cfHtml);

        Assert.Single(candidates);
        Assert.Equal(DropCandidateKind.DataUri, candidates[0].Kind);
        Assert.True(ImageDropParser.TryDecodeDataUri(candidates[0].Value, out byte[] decoded));
        Assert.Equal(sampleBytes, decoded);
    }

    [Fact]
    public void UnwrapKnownImageRedirect_ExtractsGoogleImgresUrl()
    {
        const string googleUrl = "https://www.google.com/imgres?imgurl=https%3A%2F%2Fcdn.art.example%2Fcharacter%2Fsheet.jpg&imgrefurl=https%3A%2F%2Fart.example&h=1200";

        string unwrapped = ImageDropParser.UnwrapKnownImageRedirect(googleUrl);

        Assert.Equal("https://cdn.art.example/character/sheet.jpg", unwrapped);
    }

    [Theory]
    [InlineData("sketch.webp", true)]
    [InlineData("portrait.PNG", true)]
    [InlineData("photo.jpeg", true)]
    [InlineData("notes.txt", false)]
    [InlineData("installer.exe", false)]
    [InlineData("", false)]
    public void IsSupportedImageExtension_ValidatesExpectedFormats(string path, bool expected)
    {
        Assert.Equal(expected, ImageDropParser.IsSupportedImageExtension(path));
    }
}
