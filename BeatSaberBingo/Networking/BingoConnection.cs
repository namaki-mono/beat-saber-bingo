using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BeatSaberBingo.Core.Protocol;
using IPA.Utilities.Async;

namespace BeatSaberBingo.Networking
{
    /// <summary>
    /// One WebSocket connection to the server, on Mono's built-in <see cref="ClientWebSocket"/>. Sending and
    /// receiving happen off the main thread; <see cref="MessageReceived"/> and <see cref="Closed"/> are raised on
    /// Unity's main thread, in the order frames arrived. Use a new instance per connection.
    /// </summary>
    internal sealed class BingoConnection
    {
        private const int MaxFrameBytes = 1024 * 1024;

        private readonly ClientWebSocket _socket = new ClientWebSocket();
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly ConcurrentQueue<Action> _inbox = new ConcurrentQueue<Action>();
        private Task _sendTail = Task.CompletedTask;
        private const int Open = 0, Closing = 1, Failed = 2;
        /// <summary>Open, Closing (by us: queued sends still go out) or Failed.</summary>
        private int _state;

        /// <summary>A decoded message from the server (main thread).</summary>
        public event Action<object> MessageReceived;
        /// <summary>The connection ended, with a reason for the log (main thread, once). Not raised by <see cref="Close"/>.</summary>
        public event Action<string> Closed;

        public async Task ConnectAsync(Uri uri, TimeSpan timeout)
        {
            _socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
            using (var connect = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token))
            {
                connect.CancelAfter(timeout);
                await _socket.ConnectAsync(uri, connect.Token);
            }
            _ = Task.Run(ReceiveLoop);
        }

        /// <summary>Queues a message. Sends go out one at a time, in the order they were queued. Call from the main thread.</summary>
        public void Send(object payload)
        {
            if (_state != Open) return;
            var bytes = Encoding.UTF8.GetBytes(ProtocolCodec.Encode(payload));
            _sendTail = _sendTail.ContinueWith(_ => SendNow(bytes), TaskScheduler.Default).Unwrap();
        }

        /// <summary>Ends the connection on purpose: says goodbye, and raises no <see cref="Closed"/>.</summary>
        public void Close()
        {
            if (Interlocked.CompareExchange(ref _state, Closing, Open) != Open) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    await _sendTail.ConfigureAwait(false);
                    using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
                        await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Bye", timeout.Token).ConfigureAwait(false);
                }
                catch (Exception) { /* already gone */ }
                finally
                {
                    _cts.Cancel();
                    _socket.Dispose();
                }
            });
        }

        private async Task SendNow(byte[] bytes)
        {
            try
            {
                if (_state != Failed && _socket.State == WebSocketState.Open)
                    await _socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, _cts.Token).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                Fail($"send failed: {e.Message}");
            }
        }

        private async Task ReceiveLoop()
        {
            var buffer = new byte[8192];
            var frame = new MemoryStream();
            try
            {
                while (_socket.State == WebSocketState.Open)
                {
                    var result = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer), _cts.Token).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        Fail($"server closed the connection ({_socket.CloseStatus} {_socket.CloseStatusDescription})");
                        return;
                    }
                    if (frame.Length + result.Count > MaxFrameBytes)
                    {
                        Fail("server sent a frame that is too big");
                        return;
                    }
                    frame.Write(buffer, 0, result.Count);
                    if (!result.EndOfMessage) continue;

                    string json = Encoding.UTF8.GetString(frame.GetBuffer(), 0, (int)frame.Length);
                    frame.SetLength(0);
                    if (ProtocolCodec.TryDecode(json, out var payload, out var error))
                        Post(() => MessageReceived?.Invoke(payload));
                    else if (error == ErrorCodes.UnsupportedVersion)
                        // The server speaks another version, so nothing it says can be read: report that as its answer
                        Post(() => MessageReceived?.Invoke(new ErrorMessage { Code = error }));
                    else
                        Plugin.Log.Warn($"Ignored a frame from the server ({error}).");
                }
                Fail($"connection {_socket.State}");
            }
            catch (Exception e)
            {
                Fail(e is OperationCanceledException ? "connection cancelled" : $"connection lost: {e.Message}");
            }
        }

        private void Fail(string reason)
        {
            // After our own Close, the socket ending is expected: no event
            if (Interlocked.CompareExchange(ref _state, Failed, Open) != Open) return;
            _cts.Cancel();
            Post(() => Closed?.Invoke(reason));
        }

        /// <summary>Runs on the main thread after everything queued before it.</summary>
        private void Post(Action action)
        {
            _inbox.Enqueue(action);
            UnityMainThreadTaskScheduler.Factory.StartNew(Drain);
        }

        private void Drain()
        {
            while (_inbox.TryDequeue(out var action))
            {
                try { action(); }
                catch (Exception e) { Plugin.Log.Error(e); }
            }
        }
    }
}
