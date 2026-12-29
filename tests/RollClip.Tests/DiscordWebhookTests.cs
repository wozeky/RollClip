using System.Net;
using RollClip.Core;

namespace RollClip.Tests;

public sealed class DiscordWebhookTests
{
    private const string Address = "https://discord.com/api/webhooks/123456789012345678/fake_test_webhook_token";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("https://discord.com.attacker.example/api/webhooks/123456789012345678/fake_test_webhook_token")]
    [InlineData("http://discord.com/api/webhooks/123456789012345678/fake_test_webhook_token")]
    [InlineData(Address + "?thread_id=123456789012345678")]
    public void RejectsNonCanonicalWebhookAddresses(string? address)
    {
        Assert.False(DiscordWebhook.TryReadAddress(address, out _));
    }

    [Fact]
    public void AcceptsCanonicalAddressWithWhitespaceAndTrailingSlash()
    {
        Assert.True(DiscordWebhook.TryReadAddress("  " + Address + "/  ", out var endpoint));
        Assert.Equal(Address, endpoint!.AbsoluteUri);
    }

    [Fact]
    public async Task PostsMp4ResetsPositionLeavesStreamOpenAndUsesConfirmedMessageId()
    {
        using var handler = new WebhookHandler();
        using var client = new HttpClient(handler);
        using var video = new MemoryStream([0, 1, 2]);
        video.Position = 2; // Ensure SendAsync rewinds to start
        Assert.True(DiscordWebhook.TryReadAddress(Address, out var endpoint));
        var link = await DiscordWebhook.SendAsync(client, endpoint!, video, CancellationToken.None);
        Assert.Equal("https://discord.com/channels/123/456/789", link.AbsoluteUri);
        Assert.Equal(2, handler.Calls);
        Assert.True(video.CanRead); // Caller stream remains open
    }

    [Fact]
    public async Task RejectsInvalidEndpointAndInvalidStreams()
    {
        using var client = new HttpClient(new StaticHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)));
        using var empty = new MemoryStream();
        Assert.True(DiscordWebhook.TryReadAddress(Address, out var valid));

        await Assert.ThrowsAsync<IOException>(() =>
            DiscordWebhook.SendAsync(client, new Uri("https://example.com/hook"), new MemoryStream([1]), CancellationToken.None));
        await Assert.ThrowsAsync<IOException>(() =>
            DiscordWebhook.SendAsync(client, valid!, empty, CancellationToken.None));
        await Assert.ThrowsAsync<IOException>(() =>
            DiscordWebhook.SendAsync(client, valid!, new MemoryStream(new byte[20 * 1024 * 1024 + 1]), CancellationToken.None));
        await Assert.ThrowsAsync<IOException>(() =>
            DiscordWebhook.SendAsync(client, valid!, new NonSeekableStream(), CancellationToken.None));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "invalid")]
    [InlineData(HttpStatusCode.NotFound, "invalid")]
    [InlineData(HttpStatusCode.Forbidden, "Access denied")]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, "size")]
    [InlineData(HttpStatusCode.TooManyRequests, "Rate limit")]
    [InlineData(HttpStatusCode.BadGateway, "HTTP 502")]
    public async Task MapsHttpErrorStatusCodesToSafeMessages(HttpStatusCode status, string expectedFragment)
    {
        using var client = new HttpClient(new StaticHandler(_ => new HttpResponseMessage(status)));
        using var video = new MemoryStream([1, 2, 3]);
        Assert.True(DiscordWebhook.TryReadAddress(Address, out var valid));

        var error = await Assert.ThrowsAsync<IOException>(() =>
            DiscordWebhook.SendAsync(client, valid!, video, CancellationToken.None));
        Assert.Contains(expectedFragment, error.Message);
        Assert.DoesNotContain("Discord", error.Message);
    }

    [Fact]
    public async Task WrapsMalformedJsonAndMissingIdsIntoIOException()
    {
        Assert.True(DiscordWebhook.TryReadAddress(Address, out var valid));
        using var video = new MemoryStream([1, 2, 3]);

        using (var badJsonClient = new HttpClient(new StaticHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>oops</html>") })))
        {
            await Assert.ThrowsAsync<IOException>(() =>
                DiscordWebhook.SendAsync(badJsonClient, valid!, video, CancellationToken.None));
        }

        using (var missingGuild = new HttpClient(new StaticHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"guild_id":"0"}""") })))
        {
            await Assert.ThrowsAsync<IOException>(() =>
                DiscordWebhook.SendAsync(missingGuild, valid!, video, CancellationToken.None));
        }

        using (var missingMessage = new HttpClient(new StaticHandler(req => req.Method == HttpMethod.Get
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"guild_id":"123"}""") }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"channel_id":"456"}""") })))
        {
            await Assert.ThrowsAsync<IOException>(() =>
                DiscordWebhook.SendAsync(missingMessage, valid!, video, CancellationToken.None));
        }
    }

    [Fact]
    public async Task RejectsOversizedMetadataAndUploadResponses()
    {
        Assert.True(DiscordWebhook.TryReadAddress(Address, out var valid));
        using var video = new MemoryStream([1, 2, 3]);
        var oversized = new string('a', 256 * 1024 + 1);

        using (var bigMetadata = new HttpClient(new StaticHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(oversized) })))
        {
            await Assert.ThrowsAsync<IOException>(() =>
                DiscordWebhook.SendAsync(bigMetadata, valid!, video, CancellationToken.None));
        }

        using (var bigUpload = new HttpClient(new StaticHandler(req => req.Method == HttpMethod.Get
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"guild_id":"123"}""") }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(oversized) })))
        {
            await Assert.ThrowsAsync<IOException>(() =>
                DiscordWebhook.SendAsync(bigUpload, valid!, video, CancellationToken.None));
        }
    }

    private sealed class StaticHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(respond(request));
    }

    private sealed class NonSeekableStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => 0;
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class WebhookHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            if (request.Method == HttpMethod.Get)
            {
                Assert.Equal(Address, request.RequestUri!.AbsoluteUri);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"guild_id":"123"}""") };
            }
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(Address + "?wait=true", request.RequestUri!.AbsoluteUri);
            var content = Assert.IsType<MultipartFormDataContent>(request.Content);
            var file = Assert.Single(content, part => part.Headers.ContentDisposition?.Name?.Trim('"') == "files[0]");
            Assert.Equal("rollclip.mp4", file.Headers.ContentDisposition!.FileName!.Trim('"'));
            Assert.Equal("video/mp4", file.Headers.ContentType!.MediaType);
            Assert.Equal(new byte[] { 0, 1, 2 }, await file.ReadAsByteArrayAsync(token));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"channel_id":"456","id":"789"}""") };
        }
    }
}
