using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using RollClip.Core;

namespace RollClip.App;

internal static class KillSources
{
    internal const int Port = 37383;
    internal const string FileName = "gamestate_integration_rollclip.cfg";
    internal static string Config(string token) => $$"""
        "RollClip"
        {
            "uri" "http://127.0.0.1:{{Port}}/rollclip"
            "timeout" "3.0"
            "buffer" "0.1"
            "throttle" "0.2"
            "heartbeat" "2.0"
            "auth"
            {
                "token" "{{token}}"
            }
            "data"
            {
                "provider" "1"
                "map" "1"
                "player_id" "1"
                "player_state" "1"
                "player_match_stats" "1"
            }
        }
        """;

    internal static async Task CounterStrikeAsync(string token, Action<KillPulse> signal, CancellationToken stop,
        int port = Port, Action<string>? started = null)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server =>
        {
            server.AddServerHeader = false;
            server.Limits.MaxRequestBodySize = 65536;
            server.Limits.MaxConcurrentConnections = 4;
            server.Listen(IPAddress.Loopback, port);
        });
        await using var app = builder.Build();
        var counter = new KillSignals.Counter();
        app.Run(async ctx =>
        {
            if (ctx.Request.Path != "/rollclip" || !HttpMethods.IsPost(ctx.Request.Method))
            {
                ctx.Response.StatusCode = 404;
                return;
            }
            try
            {
                using var json = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted);
                var root = json.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("auth", out var auth)
                    || auth.ValueKind != JsonValueKind.Object || !auth.TryGetProperty("token", out var secret)
                    || secret.ValueKind != JsonValueKind.String || secret.GetString() != token)
                {
                    ctx.Response.StatusCode = 403;
                    return;
                }
                var score = KillSignals.CounterStrike(root);
                lock (counter)
                {
                    long now = Environment.TickCount64;
                    int count = counter.Observe(score, now);
                    signal(new(now, score.HasValue, count, counter.Headshots));
                }
                ctx.Response.StatusCode = 200;
            }
            catch (JsonException) { ctx.Response.StatusCode = 400; }
        });
        await app.StartAsync(stop);
        started?.Invoke(app.Urls.Single());
        try { await Task.Delay(Timeout.Infinite, stop); }
        finally { await app.StopAsync(CancellationToken.None); }
    }

    internal static async Task LeagueAsync(Action<KillPulse> signal, CancellationToken stop)
    {
        // The Live Client uses local TLS. No redirects, system proxy, cookies or remote requests.
        var uri = new Uri("https://127.0.0.1:2999/liveclientdata/allgamedata");
        using var http = new HttpClient(new HttpClientHandler
        {
            UseProxy = false, AllowAutoRedirect = false, UseCookies = false,
            ServerCertificateCustomValidationCallback = (request, cert, _, _) =>
                cert is not null && request.RequestUri == uri
        }) { Timeout = TimeSpan.FromSeconds(2), MaxResponseContentBufferSize = 2_000_000 };
        var counter = new KillSignals.Counter();
        while (!stop.IsCancellationRequested)
        {
            KillScore? score = null;
            try
            {
                using var json = JsonDocument.Parse(await http.GetByteArrayAsync(uri, stop));
                score = KillSignals.League(json.RootElement);
                long now = Environment.TickCount64;
                int delta = counter.Observe(score, now);
                long[]? times = delta > 0 && score is { } player
                    ? KillSignals.LeagueMoments(json.RootElement, player, delta, now) : null;
                signal(new(now, score.HasValue, delta, Moments: times));
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
            {
                // Keep the last verified score for a short timeout. Counter drops longer gaps.
                signal(new(Environment.TickCount64, false));
            }
            await Task.Delay(score.HasValue ? 900 : 1800, stop);
        }
    }
}
