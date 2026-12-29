using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace RollClip.Core;

public interface IUploadProvider
{
    Provider Id { get; }
    Task<UploadResult> UploadAsync(string path, int limitKibPerSecond, IProgress<double>? progress,
        CancellationToken cancellationToken);
}

public sealed class UploadException(string message, bool retryable = false, TimeSpan? retryAfter = null,
    bool rejectedForCapacity = false)
    : Exception(message)
{
    public bool Retryable { get; } = retryable;
    public TimeSpan? RetryAfter { get; } = retryAfter;
    public bool RejectedForCapacity { get; } = rejectedForCapacity;
}

public sealed class FreeUploadProvider(HttpClient http, Provider provider) : IUploadProvider
{
    public Provider Id => provider;
    public const long LitterboxMaximumBytes = 1_000_000_000;
    public const long CatboxMaximumBytes = 200_000_000;

    public async Task<UploadResult> UploadAsync(string path, int limitKibPerSecond,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var isLitterbox = Id == Provider.Litterbox;
        var isCatbox = Id == Provider.Catbox;
        var endpoint = Id switch
        {
            Provider.Litterbox => "https://litterbox.catbox.moe/resources/internals/api.php",
            Provider.Catbox => "https://catbox.moe/user/api.php",
            Provider.Gofile => "https://upload.gofile.io/uploadfile",
            _ => throw new ArgumentOutOfRangeException(null, Id, "Unsupported upload provider.")
        };
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (file.Length == 0)
            throw new UploadException("File is empty.");
        if (isLitterbox && file.Length > LitterboxMaximumBytes)
            throw new UploadException("Litterbox 1 GB file limit exceeded.", rejectedForCapacity: true);
        if (isCatbox && file.Length > CatboxMaximumBytes)
            throw new UploadException("Catbox 200 MB file limit exceeded.", rejectedForCapacity: true);

        // Use a neutral name for the upload. Imported filenames stay on the local device.
        using var multipart = new MultipartFormDataContent();
        if (isLitterbox || isCatbox)
            multipart.Add(new StringContent("fileupload"), "reqtype");
        if (isLitterbox)
            multipart.Add(new StringContent("24h"), "time");
        var watch = Stopwatch.StartNew();
        var video = new VideoContent(file, Math.Max(0, limitKibPerSecond), progress, watch);
        video.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        multipart.Add(video, (isLitterbox || isCatbox) ? "fileToUpload" : "file", "rollclip.mp4");

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = multipart };
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            int status = (int)response.StatusCode;
            var retry = response.Headers.RetryAfter;
            var wait = retry?.Delta ?? (retry?.Date - DateTimeOffset.UtcNow);
            throw new UploadException($"{Id} HTTP {status} error.",
                status is 408 or 429 or >= 500 and <= 599, wait, rejectedForCapacity: status == 413);
        }

        var body = await ReadBoundedTextAsync(response.Content, 65536, cancellationToken);
        var link = Id switch
        {
            Provider.Litterbox => ParseLitterbox(body),
            Provider.Catbox => ParseCatbox(body),
            Provider.Gofile => ParseGofile(body),
            _ => throw new ArgumentOutOfRangeException(null, Id, "Unsupported upload provider.")
        };
        return new UploadResult(link, new UploadTiming(video.BodyWrittenAt ?? watch.Elapsed, watch.Elapsed));
    }

    private static async Task<string> ReadBoundedTextAsync(HttpContent content, int maxBytes, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > maxBytes)
                throw new UploadException("Service did not return a valid share link.");
            buffer.Write(chunk, 0, read);
        }
        return System.Text.Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static Uri ParseLitterbox(string body) => ValidateLink(body.Trim(), "litter.catbox.moe", "/");
    private static Uri ParseCatbox(string body) => ValidateLink(body.Trim(), "files.catbox.moe", "/");

    private static Uri ParseGofile(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            var status = root.GetProperty("status").GetString();
            if (status != "ok")
                throw new UploadException("Gofile rejected the upload.",
                    status is "error-notAvail" or "error-rateLimit", rejectedForCapacity: status == "error-limits");
            return ValidateLink(root.GetProperty("data").GetProperty("downloadPage").GetString(),
                "gofile.io", "/d/");
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new UploadException("Could not read Gofile response.");
        }
    }

    private static Uri ValidateLink(string? value, string host, string prefix)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || !uri.IsDefaultPort || uri.Host != host || uri.UserInfo.Length != 0
            || !uri.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal)
            || uri.AbsolutePath.Length <= prefix.Length || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new UploadException("Service did not return a valid share link.");
        var remainder = uri.AbsolutePath[prefix.Length..];
        if (remainder.Length == 0 || remainder.Contains('/') || remainder.Contains("..", StringComparison.Ordinal))
            throw new UploadException("Service did not return a valid share link.");
        return uri;
    }

    private sealed class VideoContent(FileStream input, int limitKibPerSecond, IProgress<double>? progress, Stopwatch transfer)
        : HttpContent
    {
        public TimeSpan? BodyWrittenAt { get; private set; }

        protected override bool TryComputeLength(out long length)
        {
            length = input.Length;
            return true;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context,
            CancellationToken cancellationToken)
        {
            input.Position = 0;
            var totalLength = input.Length;
            var pacing = Stopwatch.StartNew();
            var lastReport = TimeSpan.Zero;
            var blockSize = limitKibPerSecond > 0 ? (int)Math.Clamp(limitKibPerSecond * 256L, 1024L, 65536L) : 65536;
            var buffer = new byte[blockSize];
            long sent = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
            {
                if (limitKibPerSecond > 0)
                {
                    var wait = TimeSpan.FromSeconds((sent + read) / (limitKibPerSecond * 1024d)) - pacing.Elapsed;
                    if (wait > TimeSpan.Zero)
                        await Task.Delay(wait, cancellationToken);
                }
                await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                sent += read;
                if (pacing.Elapsed - lastReport >= TimeSpan.FromMilliseconds(200) || sent >= totalLength)
                {
                    lastReport = pacing.Elapsed;
                    if (totalLength > 0)
                        progress?.Report(Math.Clamp(100d * sent / totalLength, 0, 100));
                }
            }
            BodyWrittenAt = transfer.Elapsed;
        }
    }
}
