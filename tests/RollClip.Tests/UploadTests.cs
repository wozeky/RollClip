using System.Net;
using System.Text;
using RollClip.Core;

namespace RollClip.Tests;

public sealed class UploadTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("rollclip-tests-").FullName;

    [Theory]
    [InlineData(Provider.Litterbox, "https://litter.catbox.moe/demo.mp4")]
    [InlineData(Provider.Gofile, "https://gofile.io/d/demo")]
    [InlineData(Provider.Catbox, "https://files.catbox.moe/demo.mp4")]
    public async Task UploadSendsOriginalBytesAndReturnsValidatedLink(Provider provider, string link)
    {
        var data = Encoding.UTF8.GetBytes("CLIP_PAYLOAD");
        var path = Path.Combine(_directory, "private filename.mp4");
        await File.WriteAllBytesAsync(path, data, CancellationToken.None);
        using var client = new HttpClient(new MockHttp(async request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            var body = await request.Content!.ReadAsStringAsync(CancellationToken.None);
            Assert.Contains("CLIP_PAYLOAD", body);
            Assert.Contains("rollclip.mp4", body);
            Assert.DoesNotContain("private filename", body);
            if (provider == Provider.Litterbox)
            {
                Assert.Equal("litterbox.catbox.moe", request.RequestUri!.Host);
                Assert.Contains("fileToUpload", body);
                Assert.Contains("24h", body);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(link + "\n") };
            }
            if (provider == Provider.Catbox)
            {
                Assert.Equal("catbox.moe", request.RequestUri!.Host);
                Assert.Contains("fileToUpload", body);
                Assert.DoesNotContain("24h", body);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(link + "\n") };
            }
            Assert.Equal("https://upload.gofile.io/uploadfile", request.RequestUri!.AbsoluteUri);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new
                {
                    status = "ok", data = new { downloadPage = link, guestToken = "sensitive" }
                }))
            };
        }));

        var result = await new FreeUploadProvider(client, provider).UploadAsync(path, 0, null, CancellationToken.None);

        Assert.Equal(link, result.ShareUrl.AbsoluteUri);
        Assert.InRange(result.Timing.BodyWritten, TimeSpan.Zero, result.Timing.LinkReady);
    }

    [Theory]
    [InlineData("http://litter.catbox.moe/demo.mp4")]
    [InlineData("https://litter.catbox.moe.example.com/demo.mp4")]
    [InlineData("https://litter.catbox.moe:444/demo.mp4")]
    public async Task RejectsUntrustedLinks(string link)
    {
        var clip = await CreateLocalClip();
        using var client = new HttpClient(new MockHttp(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(link)
        })));
        await Assert.ThrowsAsync<UploadException>(() =>
            new FreeUploadProvider(client, Provider.Litterbox).UploadAsync(clip.FilePath, 0, null, CancellationToken.None));
    }

    [Fact]
    public async Task RejectsOversizedResponses()
    {
        var clip = await CreateLocalClip();
        var oversized = new string('x', 65537);
        using var client = new HttpClient(new MockHttp(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(oversized)
        })));
        await Assert.ThrowsAsync<UploadException>(() =>
            new FreeUploadProvider(client, Provider.Litterbox).UploadAsync(clip.FilePath, 0, null, CancellationToken.None));
    }

    [Fact]
    public async Task PermanentFailurePreservesTheLocalFileAndCanBeRetriedWithAnotherProvider()
    {
        var clip = await CreateLocalClip();
        var database = Path.Combine(_directory, "library.json");
        var store = new ClipStore(database);
        store.Add(clip);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var failed = new TaskCompletionSource<Clip>(TaskCreationOptions.RunContinuationsAsynchronously);
        var succeeded = new TaskCompletionSource<Clip>(TaskCreationOptions.RunContinuationsAsynchronously);
        var shareLink = new Uri("https://gofile.io/d/demo");
        var queue = new UploadQueue(store,
        [
            new StubProvider(Provider.Litterbox, () => throw new UploadException("Test failure")),
            new StubProvider(Provider.Gofile, () => new UploadResult(shareLink, new UploadTiming(default, default)))
        ], () => 0);
        queue.Changed += item =>
        {
            if (item.State == UploadState.Failed) failed.TrySetResult(item);
            if (item.State == UploadState.Uploaded) succeeded.TrySetResult(item);
        };
        queue.Enqueue(clip.Id, Provider.Litterbox);
        var worker = queue.RunAsync(stop.Token);
        await failed.Task.WaitAsync(stop.Token);
        Assert.True(File.Exists(clip.FilePath));
        queue.Enqueue(clip.Id, Provider.Gofile);
        await succeeded.Task.WaitAsync(stop.Token);

        var restored = new ClipStore(database).Find(clip.Id);
        Assert.Equal(shareLink.AbsoluteUri, restored?.ShareUrl);
        Assert.Equal(Provider.Gofile, restored?.Provider);
        Assert.True(File.Exists(clip.FilePath));
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker);
    }

    [Fact]
    public async Task CapacityRejectionMovesOptedInClipToTheOtherProvider()
    {
        var clip = await CreateLocalClip();
        var store = new ClipStore(Path.Combine(_directory, "library.json"));
        store.Add(clip);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var finished = new TaskCompletionSource<Clip>(TaskCreationOptions.RunContinuationsAsynchronously);
        var link = new Uri("https://gofile.io/d/fallback");
        var queue = new UploadQueue(store,
        [
            new StubProvider(Provider.Litterbox, () => throw new UploadException("Too large", rejectedForCapacity: true)),
            new StubProvider(Provider.Gofile, () => new UploadResult(link, new UploadTiming(default, default)))
        ], () => 0);
        queue.Changed += item =>
        {
            if (item.State == UploadState.Uploaded)
                finished.TrySetResult(item);
        };
        queue.Enqueue(clip.Id, Provider.Litterbox, Provider.Gofile);
        var worker = queue.RunAsync(stop.Token);
        var result = await finished.Task.WaitAsync(stop.Token);
        Assert.Equal(Provider.Gofile, result.Provider);
        Assert.Null(result.FallbackProvider);
        Assert.Equal(link.AbsoluteUri, result.ShareUrl);
        Assert.True(File.Exists(result.FilePath));
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker);
    }

    [Fact]
    public async Task RestartKeepsWaitingItemsAndRecoversInterruptedUploadsWithoutRepeatingThem()
    {
        var clip = await CreateLocalClip();
        var database = Path.Combine(_directory, "library.json");
        var store = new ClipStore(database);
        store.Add(clip with { State = UploadState.Uploading });
        var queued = clip with { Id = Guid.NewGuid(), State = UploadState.Queued };
        store.Add(queued);
        var recovered = new ClipStore(database);
        Assert.Equal(UploadState.Failed, recovered.Find(clip.Id)?.State);
        Assert.Equal(UploadState.Queued, recovered.Find(queued.Id)?.State);
        Assert.True(File.Exists(clip.FilePath));
    }

    [Fact]
    public async Task CancelsActiveAndWaitingUploadsWithoutDeletingLocalFiles()
    {
        var clip = await CreateLocalClip();
        var waiting = clip with { Id = Guid.NewGuid() };
        var path = Path.Combine(_directory, "library.json");
        var store = new ClipStore(path);
        store.Add(clip);
        store.Add(waiting);
        var provider = new BlockingProvider();
        using var queue = new UploadQueue(store, [provider], () => 0);
        Assert.NotNull(queue.Enqueue(clip.Id, provider.Id));
        Assert.NotNull(queue.Enqueue(waiting.Id, provider.Id));
        Assert.True(queue.Cancel(waiting.Id));

        // Bound each provider signal independently of disk I/O and worker shutdown.
        using var stop = new CancellationTokenSource();
        var worker = queue.RunAsync(stop.Token);
        try
        {
            await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.True(queue.IsActive(clip.Id));
            Assert.True(queue.Cancel(clip.Id));
            await provider.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(15));
        }
        finally
        {
            await stop.CancelAsync();
            try { await worker.WaitAsync(TimeSpan.FromSeconds(15)); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }

        var reopened = new ClipStore(path);
        Assert.Equal(UploadState.Cancelled, reopened.Find(clip.Id)?.State);
        Assert.Equal(UploadState.Cancelled, reopened.Find(waiting.Id)?.State);
        Assert.True(File.Exists(clip.FilePath));
    }

    [Fact]
    public async Task FreeUploadProviderHandlesErrorsProgressThrottlingAndLinkValidation()
    {
        var emptyPath = Path.Combine(_directory, "empty.mp4");
        await File.WriteAllBytesAsync(emptyPath, []);
        using var dummyClient = new HttpClient(new MockHttp(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));
        await Assert.ThrowsAsync<UploadException>(() =>
            new FreeUploadProvider(dummyClient, Provider.Litterbox).UploadAsync(emptyPath, 0, null, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            new FreeUploadProvider(dummyClient, (Provider)99).UploadAsync(emptyPath, 0, null, CancellationToken.None));

        var clip = await CreateLocalClip();
        using var retryClient = new HttpClient(new MockHttp(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(12));
            return Task.FromResult(response);
        }));
        var rateLimited = await Assert.ThrowsAsync<UploadException>(() =>
            new FreeUploadProvider(retryClient, Provider.Catbox).UploadAsync(clip.FilePath, 0, null, CancellationToken.None));
        Assert.True(rateLimited.Retryable);
        Assert.Equal(TimeSpan.FromSeconds(12), rateLimited.RetryAfter);

        using var capacityClient = new HttpClient(new MockHttp(_ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.RequestEntityTooLarge))));
        var tooBig = await Assert.ThrowsAsync<UploadException>(() =>
            new FreeUploadProvider(capacityClient, Provider.Litterbox).UploadAsync(clip.FilePath, 0, null, CancellationToken.None));
        Assert.True(tooBig.RejectedForCapacity);

        using var gofileErr = new HttpClient(new MockHttp(_ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"status":"error-limits"}""")
            })));
        var gofileCap = await Assert.ThrowsAsync<UploadException>(() =>
            new FreeUploadProvider(gofileErr, Provider.Gofile).UploadAsync(clip.FilePath, 0, null, CancellationToken.None));
        Assert.True(gofileCap.RejectedForCapacity);

        using var gofileBad = new HttpClient(new MockHttp(_ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("not-json") })));
        await Assert.ThrowsAsync<UploadException>(() =>
            new FreeUploadProvider(gofileBad, Provider.Gofile).UploadAsync(clip.FilePath, 0, null, CancellationToken.None));

        using var badLinkClient = new HttpClient(new MockHttp(_ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("https://litter.catbox.moe//bad") })));
        await Assert.ThrowsAsync<UploadException>(() =>
            new FreeUploadProvider(badLinkClient, Provider.Litterbox).UploadAsync(clip.FilePath, 0, null, CancellationToken.None));

        var reported = new List<double>();
        var progress = new SyncProgress(p => reported.Add(p));
        using var okClient = new HttpClient(new MockHttp(async req =>
        {
            await req.Content!.ReadAsByteArrayAsync();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("https://litter.catbox.moe/clip.mp4") };
        }));
        var res = await new FreeUploadProvider(okClient, Provider.Litterbox).UploadAsync(clip.FilePath, 1024, progress, CancellationToken.None);
        Assert.Equal("https://litter.catbox.moe/clip.mp4", res.ShareUrl.AbsoluteUri);
        Assert.Contains(100d, reported);
    }

    [Fact]
    public async Task UploadQueueValidatesEnqueueHandlesRenewRetriesAndUnexpectedErrors()
    {
        var clip = await CreateLocalClip();
        var store = new ClipStore(Path.Combine(_directory, "queue-edge.json"));
        store.Add(clip);
        var removedClip = clip with { Id = Guid.NewGuid(), State = UploadState.Uploaded, LocalRemovedAt = DateTimeOffset.UtcNow };
        store.Add(removedClip);

        var attempts = 0;
        var failed = new TaskCompletionSource<Clip>(TaskCreationOptions.RunContinuationsAsynchronously);
        var uploaded = new TaskCompletionSource<Clip>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var queue = new UploadQueue(store,
        [
            new StubProvider(Provider.Litterbox, () =>
            {
                attempts++;
                if (attempts == 1)
                    throw new InvalidOperationException("unexpected bug");
                return new UploadResult(new Uri("https://litter.catbox.moe/ok.mp4"), new UploadTiming(TimeSpan.Zero, TimeSpan.FromMilliseconds(10)));
            })
        ], () => 0);

        Assert.Throws<ArgumentOutOfRangeException>(() => queue.Enqueue(clip.Id, Provider.Gofile));
        Assert.Throws<ArgumentOutOfRangeException>(() => queue.Enqueue(clip.Id, Provider.Litterbox, Provider.Litterbox));
        Assert.Throws<ArgumentOutOfRangeException>(() => queue.Enqueue(clip.Id, Provider.Litterbox, Provider.Gofile));
        Assert.Null(queue.Enqueue(removedClip.Id, Provider.Litterbox, renew: true));
        Assert.False(queue.Cancel(clip.Id));
        Assert.False(queue.IsActive(clip.Id));

        queue.Changed += item =>
        {
            if (item.State == UploadState.Failed) failed.TrySetResult(item);
            if (item.State == UploadState.Uploaded) uploaded.TrySetResult(item);
        };

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        queue.Enqueue(clip.Id, Provider.Litterbox);
        var worker = queue.RunAsync(stop.Token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => queue.RunAsync(stop.Token));

        var failedClip = await failed.Task.WaitAsync(stop.Token);
        Assert.Equal("Upload attempt failed.", failedClip.Error);

        // Worker loop survived unexpected error and processes next enqueue
        queue.Enqueue(clip.Id, Provider.Litterbox);
        var done = await uploaded.Task.WaitAsync(stop.Token);
        Assert.NotNull(done.LinkExpiresAt);
        Assert.Equal("https://litter.catbox.moe/ok.mp4", done.ShareUrl);

        // Renew clears old ShareUrl & LinkExpiresAt
        var renewed = queue.Enqueue(clip.Id, Provider.Litterbox, renew: true);
        Assert.NotNull(renewed);
        Assert.Null(renewed!.ShareUrl);
        Assert.Null(renewed.LinkExpiresAt);
        Assert.True(queue.Cancel(clip.Id));

        await stop.CancelAsync();
        try { await worker; }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    [Fact]
    public async Task UploadQueueSchedulesRetriesReportsProgressAndHandlesAppShutdown()
    {
        var clip = await CreateLocalClip();
        var store = new ClipStore(Path.Combine(_directory, "queue-retry.json"));
        store.Add(clip);

        var retryQueued = new TaskCompletionSource<Clip>(TaskCreationOptions.RunContinuationsAsynchronously);
        var progressHit = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var queue = new UploadQueue(store,
        [
            new CustomProvider(Provider.Litterbox, (path, limit, progress, token) =>
            {
                progress?.Report(42.5);
                throw new UploadException("Litterbox HTTP 429 error.", retryable: true, retryAfter: TimeSpan.FromDays(60));
            })
        ], () => 0);

        queue.Progress += (_, pct) => progressHit.TrySetResult(pct);
        queue.Changed += item =>
        {
            if (item.State == UploadState.Queued && item.Attempts == 1)
                retryQueued.TrySetResult(item);
        };

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        queue.Enqueue(clip.Id, Provider.Litterbox);
        var worker = queue.RunAsync(stop.Token);

        Assert.Equal(42.5, await progressHit.Task.WaitAsync(stop.Token));
        var scheduled = await retryQueued.Task.WaitAsync(stop.Token);
        Assert.NotNull(scheduled.NextAttempt);
        Assert.True(scheduled.NextAttempt <= DateTimeOffset.UtcNow.AddDays(30).AddMinutes(1));
        Assert.True(scheduled.NextAttempt >= DateTimeOffset.UtcNow.AddDays(29));

        await stop.CancelAsync();
        try { await worker; }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }

        // Test shutdown cancellation during active upload marks Failed with interrupted message
        var clip2 = await CreateLocalClip();
        store.Add(clip2);
        var blocker = new BlockingProvider();
        using var queue2 = new UploadQueue(store, [blocker], () => 0);
        using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        queue2.Enqueue(clip2.Id, Provider.Litterbox);
        var worker2 = queue2.RunAsync(shutdown.Token);
        await blocker.Started.Task.WaitAsync(shutdown.Token);
        Assert.True(queue2.IsActive(clip2.Id));
        await shutdown.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker2);
        var interrupted = store.Find(clip2.Id)!;
        Assert.Equal(UploadState.Failed, interrupted.State);
        Assert.Equal("Upload interrupted while closing the app.", interrupted.Error);
    }

    private sealed class CustomProvider(Provider id, Func<string, int, IProgress<double>?, CancellationToken, Task<UploadResult>> upload)
        : IUploadProvider
    {
        public Provider Id => id;
        public Task<UploadResult> UploadAsync(string path, int limitKibPerSecond, IProgress<double>? progress, CancellationToken cancellationToken)
            => upload(path, limitKibPerSecond, progress, cancellationToken);
    }

    private sealed class SyncProgress(Action<double> onReport) : IProgress<double>
    {
        public void Report(double value) => onReport(value);
    }

    private sealed class BlockingProvider : IUploadProvider
    {
        public Provider Id => Provider.Litterbox;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Stopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<UploadResult> UploadAsync(string path, int limitKibPerSecond, IProgress<double>? progress,
            CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                throw new InvalidOperationException();
            }
            finally { Stopped.TrySetResult(); }
        }
    }

    private async Task<Clip> CreateLocalClip()
    {
        var path = Path.Combine(_directory, "test.mp4");
        await File.WriteAllBytesAsync(path, [1, 2, 3]);
        return new Clip(Guid.NewGuid(), path, "test", DateTimeOffset.UtcNow, 3, null);
    }

    private sealed class MockHttp(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => send(request);
    }

    private sealed class StubProvider(Provider id, Func<UploadResult> result) : IUploadProvider
    {
        public Provider Id => id;

        public Task<UploadResult> UploadAsync(string path, int limitKibPerSecond, IProgress<double>? progress,
            CancellationToken cancellationToken) => Task.FromResult(result());
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);
}
