using BeatSaberBingo.Core;
using BeatSaberBingo.Server;
using BeatSaberBingo.Server.BeatSaver;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<BingoServerOptions>(builder.Configuration.GetSection("Bingo"));
builder.Services.AddSingleton<IClock>(SystemClock.Instance);
builder.Services.AddSingleton<AddressLimits>();
builder.Services.AddSingleton<IBeatSaverApi>(services =>
{
    // One long-lived client that recycles its connections, so DNS changes are picked up
    var http = new HttpClient(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        AutomaticDecompression = System.Net.DecompressionMethods.All
    });
    BeatSaverApi.Configure(http, services.GetRequiredService<Microsoft.Extensions.Options.IOptions<BingoServerOptions>>().Value.BeatSaverApiUrl);
    return new BeatSaverApi(http);
});
builder.Services.AddSingleton<ITileSource>(services =>
{
    var options = services.GetRequiredService<Microsoft.Extensions.Options.IOptions<BingoServerOptions>>().Value;
    var log = services.GetRequiredService<ILoggerFactory>().CreateLogger("Maps");
    var api = services.GetRequiredService<IBeatSaverApi>();
    ITileSource beatSaver = new BeatSaverTileSource(api);

    if (!string.IsNullOrEmpty(options.MapListPath))
    {
        string path = Path.Combine(builder.Environment.ContentRootPath, options.MapListPath);
        if (File.Exists(path))
        {
            var list = MapListTileSource.Load(path);
            log.LogWarning("Offline map list {Path} ({Count} maps) replaces BeatSaver for BeatSaver rooms.", path, list.MapCount);
            beatSaver = list;
        }
        else log.LogWarning("No map list at {Path}; using BeatSaver.", path);
    }
    return new RoutingTileSource(beatSaver, new PlaylistTileSource(api));
});
builder.Services.AddSingleton<BingoServer>();
builder.Services.AddHostedService<ServerTicker>();

var app = builder.Build();

app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });
app.MapGet("/", () => "Beat Saber Bingo server");
app.Map("/ws", WebSocketEndpoint.HandleGame);
app.Map("/watch", WebSocketEndpoint.HandleOverlay);

// The caster overlay page (wwwroot/overlay)
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = file =>
    {
        var headers = file.Context.Response.Headers;
        headers.CacheControl = "no-cache";   // the page and the server change together
        headers.ContentSecurityPolicy = "default-src 'none'; script-src 'self'; style-src 'self'; img-src https://cfcdn.beatsaver.com; font-src 'self'; " +
            "connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "no-referrer";
    }
});

app.Run();

/// <summary>Exposed so tests can host the server in memory.</summary>
public partial class Program { }

namespace BeatSaberBingo.Server
{
    /// <summary>Drives <see cref="BingoServer.Tick"/> once a second.</summary>
    internal sealed class ServerTicker : BackgroundService
    {
        private readonly BingoServer _server;
        private readonly ILogger<ServerTicker> _log;

        public ServerTicker(BingoServer server, ILogger<ServerTicker> log)
        {
            _server = server;
            _log = log;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try { _server.Tick(); }
                catch (Exception e) { _log.LogError(e, "Tick failed"); }
            }
        }
    }
}
