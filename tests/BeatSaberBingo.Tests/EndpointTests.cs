using System;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BeatSaberBingo.Core.Protocol;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Xunit;

namespace BeatSaberBingo.Tests
{
    /// <summary>The real server, hosted in memory, over real WebSockets.</summary>
    public class EndpointTests : IClassFixture<WebApplicationFactory<Program>>
    {
        private readonly WebApplicationFactory<Program> _factory;

        public EndpointTests(WebApplicationFactory<Program> factory)
        {
            _factory = factory;
        }

        private static readonly Uri Ws = new Uri("ws://localhost/ws");

        private static async Task SendAsync(WebSocket socket, object payload) => await SendTextAsync(socket, ProtocolCodec.Encode(payload));

        private static Task SendTextAsync(WebSocket socket, string text) =>
            socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);

        /// <summary>The next frame, or null once the server closes.</summary>
        private static async Task<object> ReceiveAsync(WebSocket socket)
        {
            var buffer = new byte[64 * 1024];
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            int count = 0;
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, count, buffer.Length - count), timeout.Token);
                if (result.MessageType == WebSocketMessageType.Close) return null;
                count += result.Count;
            } while (!result.EndOfMessage);

            Assert.True(ProtocolCodec.TryDecode(Encoding.UTF8.GetString(buffer, 0, count), out var payload, out _));
            return payload;
        }

        [Fact]
        public async Task A_client_says_hello_and_creates_a_room()
        {
            var socket = await _factory.Server.CreateWebSocketClient().ConnectAsync(Ws, CancellationToken.None);

            await SendAsync(socket, new HelloMessage { PlayerId = "endpoint-a", Name = "Alice" });
            Assert.IsType<WelcomeMessage>(await ReceiveAsync(socket));

            await SendAsync(socket, new CreateRoomMessage());
            var room = Assert.IsType<RoomMessage>(await ReceiveAsync(socket));
            Assert.Equal("Alice", Assert.Single(room.Room.Players).Name);

            await SendAsync(socket, new LeaveRoomMessage());
            Assert.IsType<LeftRoomMessage>(await ReceiveAsync(socket));
        }

        [Fact]
        public async Task Browsers_are_refused()
        {
            var client = _factory.Server.CreateWebSocketClient();
            client.ConfigureRequest = request => request.Headers["Origin"] = "https://evil.example";

            await Assert.ThrowsAnyAsync<Exception>(() => client.ConnectAsync(Ws, CancellationToken.None));
        }

        private Task<WebSocket> OpenOverlay(string origin)
        {
            var client = _factory.Server.CreateWebSocketClient();
            client.ConfigureRequest = request => { if (origin != null) request.Headers["Origin"] = origin; };
            return client.ConnectAsync(new Uri("ws://localhost/watch"), CancellationToken.None);
        }

        [Fact]
        public async Task The_overlay_connects_from_this_servers_own_page()
        {
            var socket = await OpenOverlay("http://localhost");
            await SendAsync(socket, new WatchRoomMessage { Code = "2222" });
            Assert.Equal(ErrorCodes.RoomNotFound, Assert.IsType<ErrorMessage>(await ReceiveAsync(socket)).Code);
            Assert.Null(await ReceiveAsync(socket));
        }

        [Theory]
        [InlineData("https://evil.example")]
        [InlineData("http://localhost:8000")]
        [InlineData("null")]
        [InlineData(null)]
        public async Task Other_pages_cannot_watch(string origin) =>
            await Assert.ThrowsAnyAsync<Exception>(() => OpenOverlay(origin));

        [Fact]
        public async Task The_overlay_page_is_served_and_speaks_this_protocol_version()
        {
            var http = _factory.CreateClient();
            var page = await http.GetAsync("/overlay/");
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            Assert.Equal("text/html", page.Content.Headers.ContentType.MediaType);
            Assert.Contains("script-src 'self'", string.Join(";", page.Headers.GetValues("Content-Security-Policy")));
            Assert.Contains($"PROTOCOL_VERSION = {ProtocolCodec.Version};", await http.GetStringAsync("/overlay/overlay.js"));
            Assert.Equal("Beat Saber Bingo server", await http.GetStringAsync("/"));
        }

        [Fact]
        public async Task Plain_http_on_the_socket_path_is_a_bad_request()
        {
            var response = await _factory.CreateClient().GetAsync("/ws");
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        [Fact]
        public async Task An_old_protocol_version_gets_a_clear_error_and_a_hang_up()
        {
            var socket = await _factory.Server.CreateWebSocketClient().ConnectAsync(Ws, CancellationToken.None);
            await SendTextAsync(socket, "{\"v\":0,\"t\":\"hello\",\"d\":{\"playerId\":\"old\",\"name\":\"Old\"}}");

            var error = Assert.IsType<ErrorMessage>(await ReceiveAsync(socket));
            Assert.Equal(ErrorCodes.UnsupportedVersion, error.Code);
            Assert.Null(await ReceiveAsync(socket));
        }

        [Fact]
        public async Task An_oversized_frame_closes_the_connection()
        {
            var socket = await _factory.Server.CreateWebSocketClient().ConnectAsync(Ws, CancellationToken.None);
            await SendTextAsync(socket, new string('x', 20 * 1024));

            Assert.Null(await ReceiveAsync(socket));
            Assert.Equal(WebSocketCloseStatus.MessageTooBig, socket.CloseStatus);
        }

        [Fact]
        public async Task Flooding_messages_is_rate_limited()
        {
            var socket = await _factory.Server.CreateWebSocketClient().ConnectAsync(Ws, CancellationToken.None);
            await SendAsync(socket, new HelloMessage { PlayerId = "endpoint-flood", Name = "Flood" });
            Assert.IsType<WelcomeMessage>(await ReceiveAsync(socket));

            for (int i = 0; i < 40; i++) await SendAsync(socket, new SetTeamMessage { Team = 0 });

            object frame;
            while ((frame = await ReceiveAsync(socket)) is ErrorMessage error && error.Code != ErrorCodes.RateLimited) { }
            Assert.Equal(ErrorCodes.RateLimited, Assert.IsType<ErrorMessage>(frame).Code);
        }
    }
}
