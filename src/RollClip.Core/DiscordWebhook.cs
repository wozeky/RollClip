using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RollClip.Core;

public static partial class DiscordWebhook
{
    private const long MaxBytes = 20 * 1024 * 1024;
    private const int MaxResponseBytes = 256 * 1024;

    [GeneratedRegex(@"\Ahttps://discord\.com/api/webhooks/[0-9]{17,20}/[A-Za-z0-9_-]{20,200}/?\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AddressPattern();

    public static bool TryReadAddress(string? input, out Uri? endpoint)
    {
        endpoint = null;
        if (string.IsNullOrWhiteSpace(input))
            return false;
        var address = input.Trim();
        return AddressPattern().IsMatch(address) && Uri.TryCreate(address.TrimEnd('/'), UriKind.Absolute, out endpoint);
    }

    public static async Task<Uri> SendAsync(HttpClient client, Uri endpoint, Stream video, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(video);
        if (!TryReadAddress(endpoint.OriginalString, out var address))
            throw new IOException("Invalid webhook URL.");
        if (!video.CanSeek)
            throw new IOException("Video stream must be seekable.");
        video.Position = 0;
        if (video.Length is <= 0 or > MaxBytes)
            throw new IOException("Attachment must be between 1 byte and 20 MiB.");

        using var metadataRequest = new HttpRequestMessage(HttpMethod.Get, address);
        using var metadata = await client.SendAsync(metadataRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        EnsureSuccess(metadata);
        using var webhook = await ParseJsonAsync(metadata.Content, cancellationToken);
        if (webhook.RootElement.ValueKind != JsonValueKind.Object ||
            !TryReadId(webhook.RootElement, "guild_id", out var guild))
            throw new IOException("Webhook service did not confirm the target server.");

        using var form = new MultipartFormDataContent();
        using var payloadStream = new NonClosingStream(video);
        var file = new StreamContent(payloadStream);
        file.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        form.Add(file, "files[0]", "rollclip.mp4");
        form.Add(new StringContent("""{"allowed_mentions":{"parse":[]}}""", Encoding.UTF8, "application/json"), "payload_json");
        using var uploadRequest = new HttpRequestMessage(HttpMethod.Post, new UriBuilder(address!) { Query = "wait=true" }.Uri) { Content = form };
        using var response = await client.SendAsync(uploadRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        EnsureSuccess(response);
        using var result = await ParseJsonAsync(response.Content, cancellationToken);
        var root = result.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !TryReadId(root, "channel_id", out var channel) || !TryReadId(root, "id", out var message))
            throw new IOException("Webhook service did not confirm a message link. Check the channel before retrying.");
        return new Uri($"https://discord.com/channels/{guild}/{channel}/{message}");
    }

    private static async Task<JsonDocument> ParseJsonAsync(HttpContent content, CancellationToken cancellationToken)
    {
        try
        {
            await using var body = await content.ReadAsStreamAsync(cancellationToken);
            using var buffer = new MemoryStream();
            var chunk = new byte[4096];
            int read;
            while ((read = await body.ReadAsync(chunk, cancellationToken)) > 0)
            {
                if (buffer.Length + read > MaxResponseBytes)
                    throw new IOException("Webhook service returned an unreadable response.");
                buffer.Write(chunk, 0, read);
            }
            buffer.Position = 0;
            return await JsonDocument.ParseAsync(buffer, cancellationToken: cancellationToken);
        }
        catch (JsonException)
        {
            throw new IOException("Webhook service returned an unreadable response.");
        }
    }

    private static void EnsureSuccess(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
            throw new IOException(response.StatusCode switch
            {
                HttpStatusCode.NotFound or HttpStatusCode.Unauthorized => "Webhook was deleted or is invalid.",
                HttpStatusCode.Forbidden => "Access denied to this channel.",
                HttpStatusCode.RequestEntityTooLarge => "Attachment size was rejected.",
                HttpStatusCode.TooManyRequests => "Rate limit reached. Try again shortly.",
                _ => $"Webhook rejected the upload (HTTP {(int)response.StatusCode})."
            });
    }

    private static bool TryReadId(JsonElement root, string name, out ulong id)
    {
        id = 0;
        return root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            && ulong.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out id) && id != 0;
    }

    private sealed class NonClosingStream(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
