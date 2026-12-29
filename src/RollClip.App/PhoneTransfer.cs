using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;
using RollClip.Core;

namespace RollClip.App;

// A single read-only MP4, bound only while the sharing window is open.
internal sealed class PhoneTransfer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly CancellationTokenSource _expiry = new(TimeSpan.FromMinutes(5));
    public string Url { get; }
    public CancellationToken Expiry => _expiry.Token;

    internal static IPAddress[] Addresses() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                    n.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet)
        .Select(n => n.GetIPProperties())
        .OrderByDescending(p => p.GatewayAddresses.Count > 0)
        .SelectMany(p => p.UnicastAddresses)
        .Select(a => a.Address)
        .Where(a => a.AddressFamily == AddressFamily.InterNetwork && a.GetAddressBytes() is
            [10, _, _, _] or [192, 168, _, _] or [172, >= 16 and <= 31, _, _])
        .Distinct().ToArray();

    private PhoneTransfer(WebApplication app, string path)
    {
        _app = app;
        Url = app.Urls.Single().TrimEnd('/') + path;
    }

    internal static async Task<PhoneTransfer> StartAsync(IPAddress address, string file, CancellationToken token)
    {
        if (!IPAddress.IsLoopback(address) && !Addresses().Contains(address))
            throw new IOException("Local network address unavailable.");
        var fullPath = Path.GetFullPath(file);
        if (!string.Equals(Path.GetExtension(fullPath), ".mp4", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(fullPath) || ClipStore.HasSymbolicLinkAncestor(fullPath))
            throw new IOException("Video file unavailable for sharing.");
        var options = new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory };
        var builder = WebApplication.CreateSlimBuilder(options);
        // Never inherit extra listener endpoints from host configuration.
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server =>
        {
            server.AddServerHeader = false;
            server.Limits.MaxConcurrentConnections = 6;
            server.Limits.MaxRequestBodySize = 0;
            server.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(8);
            server.Listen(address, 0);
        });
        var app = builder.Build();
        try
        {
            var path = "/" + Convert.ToHexString(RandomNumberGenerator.GetBytes(24)) + "/RollClip.mp4";
            var pathBytes = Encoding.UTF8.GetBytes(path);
            PhoneTransfer? session = null;
            app.Run(async context =>
            {
                var current = Volatile.Read(ref session);
                var request = context.Request;
                var requestBytes = Encoding.UTF8.GetBytes(request.Path.Value ?? "");
                if (current is null || current.Expiry.IsCancellationRequested ||
                    !CryptographicOperations.FixedTimeEquals(requestBytes, pathBytes) ||
                    !(HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)))
                {
                    context.Response.StatusCode = 404;
                    return;
                }
                context.Response.Headers.CacheControl = "no-store";
                context.Response.Headers["Referrer-Policy"] = "no-referrer";
                context.Response.Headers["X-Content-Type-Options"] = "nosniff";
                context.Response.Headers["Content-Security-Policy"] = "default-src 'none'; sandbox";
                using var abort = current.Expiry.Register(context.Abort);
                await Results.File(fullPath, "video/mp4", "RollClip.mp4", enableRangeProcessing: true)
                    .ExecuteAsync(context);
            });
            await app.StartAsync(token);
            var started = new PhoneTransfer(app, path);
            Volatile.Write(ref session, started);
            return started;
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _expiry.CancelAsync();
        try { await _app.StopAsync(TimeSpan.FromSeconds(3)); }
        finally { await _app.DisposeAsync(); _expiry.Dispose(); }
    }
}
