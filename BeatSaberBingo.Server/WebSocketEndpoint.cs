using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;
using BeatSaberBingo.Core;
using BeatSaberBingo.Core.Protocol;
using Microsoft.Extensions.Options;

namespace BeatSaberBingo.Server
{
    /// <summary>
    /// Accepts game clients on /ws and caster overlays on /watch, and turns frames into <see cref="BingoServer"/> calls. Enforces the
    /// transport limits: no foreign web pages, connection caps, frame size, message rate, a hello deadline.
    /// </summary>
    public static class WebSocketEndpoint
    {
        /// <summary>The game. It never sends an Origin header and browsers always do, so refusing the header stops any web page
        /// from using a visitor's browser to play.</summary>
        public static Task HandleGame(HttpContext context, BingoServer server, AddressLimits limits,
            IOptions<BingoServerOptions> options, IClock clock) =>
            Handle(context, server, limits, options, clock, overlay: false, allowed: !context.Request.Headers.ContainsKey("Origin"));

        /// <summary>The overlay page, which this server serves itself: only pages from this same host may connect.</summary>
        public static Task HandleOverlay(HttpContext context, BingoServer server, AddressLimits limits,
            IOptions<BingoServerOptions> options, IClock clock) =>
            Handle(context, server, limits, options, clock, overlay: true, allowed: IsSameHost(context.Request));

        /// <summary>Compares hosts, not schemes: behind a proxy that does the TLS, this server only ever sees http.</summary>
        private static bool IsSameHost(HttpRequest request) =>
            Uri.TryCreate(request.Headers.Origin.ToString(), UriKind.Absolute, out var origin) &&
            string.Equals(origin.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase);

        private static async Task Handle(HttpContext context, BingoServer server, AddressLimits limits,
            IOptions<BingoServerOptions> options, IClock clock, bool overlay, bool allowed)
        {
            var o = options.Value;
            if (!context.WebSockets.IsWebSocketRequest)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            if (!allowed)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            string address = ClientAddress(context, o);
            if (!limits.TryOpenConnection(address))
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                return;
            }

            try
            {
                using var socket = await context.WebSockets.AcceptWebSocketAsync();
                var link = new WebSocketLink(socket, address, o.OutboxSize);
                var session = server.Connect(link, overlay);
                var sending = link.RunSendLoopAsync();
                try
                {
                    await ReceiveLoop(socket, session, server, link, o, clock, context.RequestAborted);
                }
                finally
                {
                    server.Disconnect(session);
                    link.Close();
                    await sending;
                }
            }
            finally
            {
                limits.CloseConnection(address);
            }
        }

        private static string ClientAddress(HttpContext context, BingoServerOptions o)
        {
            if (!string.IsNullOrEmpty(o.ClientAddressHeader))
            {
                string forwarded = context.Request.Headers[o.ClientAddressHeader].FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(forwarded)) return forwarded.Trim();
            }
            return context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        }

        private static async Task ReceiveLoop(WebSocket socket, ClientSession session, BingoServer server, WebSocketLink link,
            BingoServerOptions o, IClock clock, CancellationToken aborted)
        {
            var bucket = new TokenBucket(o.MessagesPerSecond, o.MessageBurst, clock.UtcNow);
            var buffer = new byte[4096];
            using var message = new MemoryStream();

            // No hello (or room to watch) in time: hang up
            using var helloDeadline = new CancellationTokenSource(o.HelloTimeout);
            using var _ = helloDeadline.Token.Register(() => { if (!session.Welcomed) link.Abort(); });

            while (socket.State == WebSocketState.Open && !aborted.IsCancellationRequested)
            {
                WebSocketReceiveResult result;
                try
                {
                    result = await socket.ReceiveAsync(buffer, aborted);
                }
                catch (Exception e) when (e is WebSocketException || e is OperationCanceledException)
                {
                    return;
                }

                if (result.MessageType == WebSocketMessageType.Close) return;
                if (result.MessageType != WebSocketMessageType.Text)
                {
                    link.CloseWith(WebSocketCloseStatus.InvalidMessageType, "Text frames only.");
                    return;
                }

                if (message.Length + result.Count > o.MaxMessageBytes)
                {
                    link.CloseWith(WebSocketCloseStatus.MessageTooBig, "Message too big.");
                    return;
                }
                message.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage) continue;

                string json;
                try
                {
                    json = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(message.GetBuffer(), 0, (int)message.Length);
                }
                catch (DecoderFallbackException)
                {
                    link.CloseWith(WebSocketCloseStatus.InvalidPayloadData, "Invalid UTF-8.");
                    return;
                }
                message.SetLength(0);

                if (!bucket.TryTake(clock.UtcNow))
                {
                    link.Send(ProtocolCodec.Encode(new ErrorMessage { Code = ErrorCodes.RateLimited, Message = "Too many messages." }));
                    link.Close();
                    return;
                }

                if (!ProtocolCodec.TryDecode(json, out var payload, out var error))
                {
                    string text = error == ErrorCodes.UnsupportedVersion
                        ? $"This server speaks protocol version {ProtocolCodec.Version}. Update Beat Saber Bingo."
                        : "Malformed message.";
                    link.Send(ProtocolCodec.Encode(new ErrorMessage { Code = error, Message = text }));
                    link.Close();
                    return;
                }

                server.Receive(session, payload);
            }
        }
    }

    /// <summary>
    /// A client's outgoing side: frames queue in a bounded channel and one loop sends them, since a WebSocket
    /// allows one send at a time. A client that stops reading fills its queue and is dropped.
    /// </summary>
    internal sealed class WebSocketLink : IClientLink
    {
        private readonly WebSocket _socket;
        private readonly Channel<string> _outbox;

        public WebSocketLink(WebSocket socket, string address, int outboxSize)
        {
            _socket = socket;
            Address = address;
            _outbox = Channel.CreateBounded<string>(new BoundedChannelOptions(outboxSize) { SingleReader = true });
        }

        public string Address { get; }

        public void Send(string frame)
        {
            if (!_outbox.Writer.TryWrite(frame) && !_outbox.Reader.Completion.IsCompleted) Abort();
        }

        /// <summary>Stops accepting frames; the send loop flushes what is queued, then closes the socket.</summary>
        public void Close() => _outbox.Writer.TryComplete();

        public void Abort()
        {
            _outbox.Writer.TryComplete();
            _socket.Abort();
        }

        private WebSocketCloseStatus _closeStatus = WebSocketCloseStatus.NormalClosure;
        private string _closeReason = "Bye";

        /// <summary>Like <see cref="Close"/>, but the close frame says why. The send loop is the only place that closes.</summary>
        public void CloseWith(WebSocketCloseStatus status, string reason)
        {
            _closeStatus = status;
            _closeReason = reason;
            _outbox.Writer.TryComplete();
        }

        public async Task RunSendLoopAsync()
        {
            try
            {
                await foreach (var frame in _outbox.Reader.ReadAllAsync())
                {
                    if (_socket.State != WebSocketState.Open) break;
                    await _socket.SendAsync(Encoding.UTF8.GetBytes(frame), WebSocketMessageType.Text, true, CancellationToken.None);
                }
                if (_socket.State == WebSocketState.Open || _socket.State == WebSocketState.CloseReceived)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await _socket.CloseOutputAsync(_closeStatus, _closeReason, timeout.Token);
                }
            }
            catch (Exception e) when (e is WebSocketException || e is OperationCanceledException || e is ObjectDisposedException)
            {
                // The client went away; nothing left to do
            }
        }
    }
}
