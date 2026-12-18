using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media.Imaging;

namespace RefFloat.Services;

public enum DropCandidateKind
{
    LocalFile,
    DataUri,
    RemoteUrl,
    RawBytes
}

public sealed record DropCandidate(
    DropCandidateKind Kind,
    string? Value,
    string? Referer,
    byte[]? RawBytes,
    string DisplayName);

public sealed record ExtractedDropBatch(
    bool IsMultiFileDrop,
    IReadOnlyList<DropCandidate> Candidates);

public sealed partial class ImageDropParser
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp", ".tif", ".tiff"
    };

    private static readonly HttpClient SharedHttpClient = CreateHttpClient();

    [GeneratedRegex(@"<img\b[^>]*?>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ImgTagRegex();

    [GeneratedRegex(@"\b(src|data-src|srcset)\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ImgAttrRegex();

    [GeneratedRegex(@"^SourceURL:([^\r\n]+)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex CfHtmlSourceUrlRegex();

    [GeneratedRegex(@"^data:image\/[a-zA-Z0-9.+\-]+(?:;[^,]+)*;base64,(.+)$", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex DataUriRegex();

    public static bool IsSupportedImageExtension(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string ext = Path.GetExtension(path);
        return !string.IsNullOrEmpty(ext) && SupportedExtensions.Contains(ext);
    }

    public static IReadOnlyList<DropCandidate> ExtractCandidatesFromHtml(string? cfHtml)
    {
        if (string.IsNullOrWhiteSpace(cfHtml))
        {
            return [];
        }

        string? sourceUrl = null;
        Uri? baseUri = null;
        Match sourceMatch = CfHtmlSourceUrlRegex().Match(cfHtml);
        if (sourceMatch.Success)
        {
            string rawSource = sourceMatch.Groups[1].Value.Trim();
            if (Uri.TryCreate(rawSource, UriKind.Absolute, out Uri? parsedBase) &&
                (parsedBase.Scheme == Uri.UriSchemeHttp || parsedBase.Scheme == Uri.UriSchemeHttps))
            {
                sourceUrl = rawSource;
                baseUri = parsedBase;
            }
        }

        var results = new List<DropCandidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match imgMatch in ImgTagRegex().Matches(cfHtml))
        {
            string? src = null;
            string? dataSrc = null;
            string? srcset = null;

            foreach (Match attr in ImgAttrRegex().Matches(imgMatch.Value))
            {
                string key = attr.Groups[1].Value.ToLowerInvariant();
                string val = attr.Groups[2].Success ? attr.Groups[2].Value
                    : attr.Groups[3].Success ? attr.Groups[3].Value
                    : attr.Groups[4].Value;
                val = WebUtility.HtmlDecode(val.Trim());

                if (string.IsNullOrWhiteSpace(val))
                {
                    continue;
                }

                switch (key)
                {
                    case "src":
                        src ??= val;
                        break;
                    case "data-src":
                        dataSrc ??= val;
                        break;
                    case "srcset":
                        srcset ??= ExtractFirstSrcsetUrl(val);
                        break;
                }
            }

            string? chosen = src ?? dataSrc ?? srcset;
            if (string.IsNullOrWhiteSpace(chosen))
            {
                continue;
            }

            if (chosen.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
            {
                if (seen.Add(chosen))
                {
                    results.Add(new DropCandidate(DropCandidateKind.DataUri, chosen, sourceUrl, null, "Web image"));
                }

                continue;
            }

            string resolved = ResolveUrl(chosen, baseUri);
            resolved = UnwrapKnownImageRedirect(resolved);

            if (Uri.TryCreate(resolved, UriKind.Absolute, out Uri? absUri) &&
                (absUri.Scheme == Uri.UriSchemeHttp || absUri.Scheme == Uri.UriSchemeHttps))
            {
                if (seen.Add(resolved))
                {
                    results.Add(new DropCandidate(DropCandidateKind.RemoteUrl, resolved, sourceUrl, null, DeriveDisplayNameFromUrl(absUri)));
                }
            }
        }

        return results;
    }

    public static DropCandidate? ExtractCandidateFromUrlOrText(string? text, string? referer = null)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string trimmed = text.Trim().Trim('"');
        if (trimmed.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
        {
            return new DropCandidate(DropCandidateKind.DataUri, trimmed, referer, null, "Pasted image");
        }

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri))
        {
            if (uri.IsFile && File.Exists(uri.LocalPath) && IsSupportedImageExtension(uri.LocalPath))
            {
                return new DropCandidate(DropCandidateKind.LocalFile, uri.LocalPath, null, null, Path.GetFileName(uri.LocalPath));
            }

            if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            {
                string unwrapped = UnwrapKnownImageRedirect(trimmed);
                Uri finalUri = Uri.TryCreate(unwrapped, UriKind.Absolute, out Uri? u) ? u : uri;
                return new DropCandidate(DropCandidateKind.RemoteUrl, unwrapped, referer, null, DeriveDisplayNameFromUrl(finalUri));
            }
        }

        if (File.Exists(trimmed) && IsSupportedImageExtension(trimmed))
        {
            return new DropCandidate(DropCandidateKind.LocalFile, trimmed, null, null, Path.GetFileName(trimmed));
        }

        return null;
    }

    public static bool TryDecodeDataUri(string? dataUri, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrWhiteSpace(dataUri))
        {
            return false;
        }

        Match match = DataUriRegex().Match(dataUri.Trim());
        if (!match.Success)
        {
            return false;
        }

        string b64 = match.Groups[1].Value.Replace("\r", "").Replace("\n", "").Trim();
        try
        {
            bytes = Convert.FromBase64String(b64);
            return bytes.Length > 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static string UnwrapKnownImageRedirect(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            return url;
        }

        if (uri.Host.Contains("google.", StringComparison.OrdinalIgnoreCase) &&
            uri.AbsolutePath.Equals("/imgres", StringComparison.OrdinalIgnoreCase))
        {
            string? target = TryGetQueryParam(uri.Query, "imgurl");
            if (!string.IsNullOrWhiteSpace(target) &&
                Uri.TryCreate(target, UriKind.Absolute, out Uri? inner) &&
                (inner.Scheme == Uri.UriSchemeHttp || inner.Scheme == Uri.UriSchemeHttps))
            {
                return target;
            }
        }

        return url;
    }

    public static ExtractedDropBatch ExtractFromDataObject(IDataObject data)
    {
        if (data.GetDataPresent(DataFormats.FileDrop))
        {
            if (data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            {
                var fileCandidates = files
                    .Where(f => !string.IsNullOrWhiteSpace(f) && File.Exists(f) && IsSupportedImageExtension(f))
                    .Select(f => new DropCandidate(DropCandidateKind.LocalFile, f, null, null, Path.GetFileName(f)))
                    .ToList();

                if (fileCandidates.Count > 0)
                {
                    return new ExtractedDropBatch(true, fileCandidates);
                }
            }
        }

        var list = new List<DropCandidate>();

        if (data.GetDataPresent("HTML Format") && data.GetData("HTML Format") is string html && !string.IsNullOrWhiteSpace(html))
        {
            list.AddRange(ExtractCandidatesFromHtml(html));
        }

        string? urlText = ReadUrlFormat(data, "UniformResourceLocatorW", Encoding.Unicode)
            ?? ReadUrlFormat(data, "UniformResourceLocator", Encoding.ASCII);

        if (!string.IsNullOrWhiteSpace(urlText))
        {
            DropCandidate? urlCandidate = ExtractCandidateFromUrlOrText(urlText);
            if (urlCandidate is not null && !list.Any(c => string.Equals(c.Value, urlCandidate.Value, StringComparison.OrdinalIgnoreCase)))
            {
                list.Add(urlCandidate);
            }
        }

        if (data.GetDataPresent(DataFormats.UnicodeText) && data.GetData(DataFormats.UnicodeText) is string unicodeText)
        {
            DropCandidate? textCandidate = ExtractCandidateFromUrlOrText(unicodeText);
            if (textCandidate is not null && !list.Any(c => string.Equals(c.Value, textCandidate.Value, StringComparison.OrdinalIgnoreCase)))
            {
                list.Add(textCandidate);
            }
        }
        else if (data.GetDataPresent(DataFormats.Text) && data.GetData(DataFormats.Text) is string plainText)
        {
            DropCandidate? textCandidate = ExtractCandidateFromUrlOrText(plainText);
            if (textCandidate is not null && !list.Any(c => string.Equals(c.Value, textCandidate.Value, StringComparison.OrdinalIgnoreCase)))
            {
                list.Add(textCandidate);
            }
        }

        if (data.GetDataPresent("PNG") && data.GetData("PNG") is MemoryStream pngStream)
        {
            byte[] bytes = pngStream.ToArray();
            if (bytes.Length > 0)
            {
                list.Add(new DropCandidate(DropCandidateKind.RawBytes, null, null, bytes, "Dropped PNG"));
            }
        }

        if (data.GetDataPresent(DataFormats.Bitmap) && data.GetData(DataFormats.Bitmap) is BitmapSource bitmap)
        {
            byte[] bytes = EncodeBitmapAsPng(bitmap);
            if (bytes.Length > 0)
            {
                list.Add(new DropCandidate(DropCandidateKind.RawBytes, null, null, bytes, "Dropped bitmap"));
            }
        }

        return new ExtractedDropBatch(false, list);
    }

    public static ExtractedDropBatch ExtractFromClipboard()
    {
        if (Clipboard.ContainsFileDropList())
        {
            var files = Clipboard.GetFileDropList();
            var fileCandidates = new List<DropCandidate>();
            foreach (string? file in files)
            {
                if (!string.IsNullOrWhiteSpace(file) && File.Exists(file) && IsSupportedImageExtension(file))
                {
                    fileCandidates.Add(new DropCandidate(DropCandidateKind.LocalFile, file, null, null, Path.GetFileName(file)));
                }
            }

            if (fileCandidates.Count > 0)
            {
                return new ExtractedDropBatch(true, fileCandidates);
            }
        }

        var candidates = new List<DropCandidate>();

        if (Clipboard.ContainsData("PNG") && Clipboard.GetData("PNG") is MemoryStream pngStream)
        {
            byte[] bytes = pngStream.ToArray();
            if (bytes.Length > 0)
            {
                candidates.Add(new DropCandidate(DropCandidateKind.RawBytes, null, null, bytes, "Clipboard PNG"));
            }
        }

        if (Clipboard.ContainsImage())
        {
            BitmapSource? bitmap = Clipboard.GetImage();
            if (bitmap is not null)
            {
                byte[] bytes = EncodeBitmapAsPng(bitmap);
                if (bytes.Length > 0)
                {
                    candidates.Add(new DropCandidate(DropCandidateKind.RawBytes, null, null, bytes, "Clipboard image"));
                }
            }
        }

        if (Clipboard.ContainsText())
        {
            DropCandidate? textCandidate = ExtractCandidateFromUrlOrText(Clipboard.GetText());
            if (textCandidate is not null)
            {
                candidates.Add(textCandidate);
            }
        }

        return new ExtractedDropBatch(false, candidates);
    }

    public async Task<byte[]> DownloadImageBytesAsync(string url, string? referer = null, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException("Unsupported image URL.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (!string.IsNullOrWhiteSpace(referer) &&
            Uri.TryCreate(referer, UriKind.Absolute, out Uri? refUri) &&
            (refUri.Scheme == Uri.UriSchemeHttp || refUri.Scheme == Uri.UriSchemeHttps))
        {
            request.Headers.Referrer = refUri;
        }
        else
        {
            request.Headers.Referrer = new Uri(uri.GetLeftPart(UriPartial.Authority) + "/");
        }

        using HttpResponseMessage response = await SharedHttpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"Image host returned {(int)response.StatusCode}.");
        }

        string? mediaType = response.Content.Headers.ContentType?.MediaType;
        if (!string.IsNullOrWhiteSpace(mediaType) &&
            mediaType.Contains("html", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Dropped link returned a webpage instead of an image.");
        }

        long? contentLength = response.Content.Headers.ContentLength;
        if (contentLength.HasValue && contentLength.Value > TempSessionStore.MaxImageBytes)
        {
            throw new InvalidOperationException("Remote image exceeds 35 MB size limit.");
        }

        await using Stream stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var memory = new MemoryStream();
        byte[] buffer = new byte[64 * 1024];
        long total = 0;

        while (true)
        {
            int read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > TempSessionStore.MaxImageBytes)
            {
                throw new InvalidOperationException("Remote image exceeds 35 MB size limit.");
            }

            memory.Write(buffer, 0, read);
        }

        return memory.ToArray();
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = true
        };

        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        client.DefaultRequestHeaders.Accept.ParseAdd("image/webp,image/png,image/jpeg,image/gif,image/*,*/*;q=0.8");
        return client;
    }

    private static string? ReadUrlFormat(IDataObject data, string format, Encoding encoding)
    {
        if (!data.GetDataPresent(format))
        {
            return null;
        }

        object? raw = data.GetData(format);
        if (raw is string str)
        {
            return str.TrimEnd('\0');
        }

        if (raw is MemoryStream ms)
        {
            return encoding.GetString(ms.ToArray()).TrimEnd('\0');
        }

        return null;
    }

    private static byte[] EncodeBitmapAsPng(BitmapSource source)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private static string? ExtractFirstSrcsetUrl(string srcset)
    {
        string firstCandidate = srcset.Split(',')[0].Trim();
        if (string.IsNullOrEmpty(firstCandidate))
        {
            return null;
        }

        int spaceIndex = firstCandidate.IndexOfAny([' ', '\t']);
        return spaceIndex > 0 ? firstCandidate[..spaceIndex] : firstCandidate;
    }

    private static string ResolveUrl(string rawUrl, Uri? baseUri)
    {
        if (rawUrl.StartsWith("//", StringComparison.Ordinal))
        {
            return $"https:{rawUrl}";
        }

        if (baseUri is not null && Uri.TryCreate(baseUri, rawUrl, out Uri? combined))
        {
            return combined.ToString();
        }

        return rawUrl;
    }

    private static string? TryGetQueryParam(string query, string key)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return null;
        }

        ReadOnlySpan<char> trimmed = query.AsSpan().TrimStart('?');
        foreach (string part in trimmed.ToString().Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            string k = Uri.UnescapeDataString(part[..eq].Replace('+', ' '));
            if (k.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                return Uri.UnescapeDataString(part[(eq + 1)..].Replace('+', ' '));
            }
        }

        return null;
    }

    private static string DeriveDisplayNameFromUrl(Uri uri)
    {
        string segment = Path.GetFileName(uri.AbsolutePath);
        return string.IsNullOrWhiteSpace(segment) ? uri.Host : segment;
    }
}
