using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace WardType.Core.Updates;

/// <summary>
/// Shared HTTPS client helpers enforcing manual redirect validation (no HTTPS->HTTP downgrades)
/// and strict byte-length limits across GitHub API calls, asset downloads, and ZIP extraction.
/// </summary>
internal static class GitHubHttpsClient
{
    internal static HttpClient CreateClient(TimeSpan? timeout = null, bool acceptGitHubJson = false)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        var client = new HttpClient(handler);
        if (timeout.HasValue)
            client.Timeout = timeout.Value;

        var ver = typeof(GitHubHttpsClient).Assembly.GetName().Version ?? new Version(1, 0, 0);
        client.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("WardType", $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}"));
        if (acceptGitHubJson)
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    internal static bool IsSafeHttps(Uri? uri) =>
        uri != null &&
        uri.IsAbsoluteUri &&
        uri.Scheme == Uri.UriSchemeHttps &&
        !string.IsNullOrEmpty(uri.Host) &&
        string.IsNullOrEmpty(uri.UserInfo);

    internal static async Task<HttpResponseMessage> SendWithValidatedRedirectsAsync(
        HttpClient client,
        Uri initialUri,
        int maxHops,
        HttpCompletionOption completionOption,
        Func<Exception> unsafeRedirectExceptionFactory,
        Func<int, Exception> nonSuccessExceptionFactory,
        Func<Exception> tooManyRedirectsExceptionFactory,
        CancellationToken token)
    {
        if (!IsSafeHttps(initialUri))
            throw unsafeRedirectExceptionFactory();

        Uri current = initialUri;
        for (int hop = 0; hop < maxHops; hop++)
        {
            var candidate = await client.GetAsync(current, completionOption, token).ConfigureAwait(false);
            int code = (int)candidate.StatusCode;
            if (code is >= 300 and < 400)
            {
                var next = candidate.Headers.Location;
                candidate.Dispose();
                if (next == null || !Uri.TryCreate(current, next, out var resolved) || !IsSafeHttps(resolved))
                    throw unsafeRedirectExceptionFactory();
                current = resolved;
                continue;
            }

            if (!candidate.IsSuccessStatusCode)
            {
                candidate.Dispose();
                throw nonSuccessExceptionFactory(code);
            }

            return candidate;
        }

        throw tooManyRedirectsExceptionFactory();
    }

    internal static async Task<string> ReadLimitedTextAsync(
        HttpResponseMessage response,
        long maxBytes,
        Func<Exception> tooLargeExceptionFactory,
        CancellationToken token)
    {
        if (response.Content.Headers.ContentLength is { } contentLength && contentLength > maxBytes)
            throw tooLargeExceptionFactory();

        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var bufferStream = new MemoryStream();
        byte[] chunk = new byte[16384];
        long total = 0;

        while (true)
        {
            int read = await stream.ReadAsync(chunk, token).ConfigureAwait(false);
            if (read == 0) break;

            total += read;
            if (total > maxBytes)
                throw tooLargeExceptionFactory();

            bufferStream.Write(chunk, 0, read);
        }

        Encoding encoding = Encoding.UTF8;
        string? charset = response.Content.Headers.ContentType?.CharSet;
        if (!string.IsNullOrWhiteSpace(charset))
        {
            try { encoding = Encoding.GetEncoding(charset.Trim('"')); }
            catch (ArgumentException) { }
        }

        bufferStream.Position = 0;
        using var reader = new StreamReader(bufferStream, encoding, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    internal static async Task DownloadToFileAsync(
        HttpResponseMessage response,
        string destinationPath,
        FileMode fileMode,
        long expectedExactSize,
        long maxAllowedBytes,
        Func<Exception> tooLargeExceptionFactory,
        Func<Exception> sizeMismatchExceptionFactory,
        IProgress<int>? progress,
        CancellationToken token)
    {
        long? contentLength = response.Content.Headers.ContentLength;
        if (contentLength.HasValue && (contentLength.Value > maxAllowedBytes ||
            (expectedExactSize > 0 && contentLength.Value > expectedExactSize)))
        {
            throw tooLargeExceptionFactory();
        }

        long progressDenominator = expectedExactSize > 0 ? expectedExactSize : (contentLength ?? 0);

        await using var netStream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using var fileStream = new FileStream(destinationPath, fileMode, FileAccess.Write, FileShare.None, 81920, useAsync: true);

        byte[] buffer = new byte[81920];
        long totalRead = 0;
        int lastPct = -1;

        while (true)
        {
            int read = await netStream.ReadAsync(buffer, token).ConfigureAwait(false);
            if (read == 0) break;

            totalRead += read;
            if (totalRead > maxAllowedBytes || (expectedExactSize > 0 && totalRead > expectedExactSize))
                throw tooLargeExceptionFactory();

            await fileStream.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);

            if (progressDenominator > 0)
            {
                int pct = (int)Math.Clamp(totalRead * 100L / progressDenominator, 0, 100);
                if (pct != lastPct)
                {
                    lastPct = pct;
                    progress?.Report(pct);
                }
            }
        }

        if (expectedExactSize > 0 && totalRead != expectedExactSize)
            throw sizeMismatchExceptionFactory();

        if (progressDenominator <= 0 || lastPct < 100)
            progress?.Report(100);
    }

    internal static void CopyBounded(Stream source, Stream destination, long maxBytes, Func<Exception> tooLargeExceptionFactory)
    {
        byte[] buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > maxBytes)
                throw tooLargeExceptionFactory();
            destination.Write(buffer, 0, read);
        }
    }
}
