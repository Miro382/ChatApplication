using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace ChatApp.Source
{
    /// <summary>
    /// WebSocket spojenie so ChatApp.Server – drží ho pri živote (automatický reconnect)
    /// a udalosti hlási už na UI vlákne, takže view s nimi môže pracovať priamo.
    /// </summary>
    public class ChatSocketClient
    {
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

        private const int ReconnectDelayMs = 3000;

        private readonly int _userId;
        private readonly CancellationTokenSource _cts = new();
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        private ClientWebSocket? _socket;

        public ChatSocketClient(int userId) => _userId = userId;

        public bool IsConnected { get; private set; }

        /// <summary>Server potvrdil prihlásenie; parameter = id priateľov, ktorí sú online.</summary>
        public event Action<List<int>>? Connected;
        public event Action? Disconnected;
        public event Action<ChatMessageDto>? MessageReceived;
        public event Action<int, bool>? PresenceChanged;
        /// <summary>Odpoveď na <see cref="RequestPresenceAsync"/> – kompletný zoznam online priateľov.</summary>
        public event Action<List<int>>? PresenceListReceived;
        /// <summary>Daný používateľ nám práve píše správu.</summary>
        public event Action<int>? TypingReceived;
        public event Action? FriendsChanged;
        public event Action<string>? ServerError;

        public void Start() => _ = Task.Run(RunAsync);

        public void Stop()
        {
            _cts.Cancel();
            try { _socket?.Abort(); } catch { }
        }

        public Task SendChatMessageAsync(int toUserId, string text)
            => SendPayloadAsync(new { type = "send_message", toUserId, text, kind = MessageKind.Text });

        public Task SendGifAsync(int toUserId, byte[] gifBytes)
            => SendPayloadAsync(new { type = "send_message", toUserId, text = Convert.ToBase64String(gifBytes), kind = MessageKind.Gif });

        public Task SendFileAsync(int toUserId, string fileName, byte[] fileBytes)
        {
            string text = JsonSerializer.Serialize(new
            {
                fileName,
                size = fileBytes.Length,
                dataBase64 = Convert.ToBase64String(fileBytes),
            }, JsonOptions);

            return SendPayloadAsync(new { type = "send_message", toUserId, text, kind = MessageKind.File });
        }

        public Task SendTypingAsync(int toUserId)
            => SendPayloadAsync(new { type = "typing", toUserId });

        /// <summary>Vyžiada si od servera čerstvý zoznam online priateľov (odpoveď = PresenceListReceived).</summary>
        public Task RequestPresenceAsync()
            => SendPayloadAsync(new { type = "refresh_presence" });

        /// <summary>Požiada server, aby danému používateľovi poslal pokyn na obnovenie zoznamu priateľov.</summary>
        public Task NotifyFriendsChangedAsync(int toUserId)
            => SendPayloadAsync(new { type = "notify_friends_changed", toUserId });

        private async Task RunAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    using var socket = new ClientWebSocket();
                    await socket.ConnectAsync(new Uri(ServerConfig.WebSocketUrl), _cts.Token);
                    _socket = socket;

                    await SendPayloadAsync(new { type = "auth", userId = _userId });
                    await ReceiveLoopAsync(socket);
                }
                catch (OperationCanceledException)
                {
                }
                catch
                {
                    // server nebeží alebo spadlo spojenie – skúsime znova
                }
                finally
                {
                    _socket = null;
                    IsConnected = false;
                    // hlási sa aj po neúspešnom pokuse o pripojenie, aby UI ukazovalo pravdivý stav
                    RaiseOnUi(() => Disconnected?.Invoke());
                }

                if (_cts.IsCancellationRequested)
                    break;

                try { await Task.Delay(ReconnectDelayMs, _cts.Token); }
                catch (OperationCanceledException) { break; }
            }
        }

        private async Task ReceiveLoopAsync(ClientWebSocket socket)
        {
            var buffer = new byte[8 * 1024];

            while (!_cts.IsCancellationRequested)
            {
                using var stream = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), _cts.Token);
                    if (result.MessageType == WebSocketMessageType.Close)
                        return;

                    stream.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                ServerEvent? serverEvent;
                try
                {
                    serverEvent = JsonSerializer.Deserialize<ServerEvent>(
                        Encoding.UTF8.GetString(stream.ToArray()), JsonOptions);
                }
                catch (JsonException)
                {
                    continue;
                }

                if (serverEvent is not null)
                    HandleEvent(serverEvent);
            }
        }

        private void HandleEvent(ServerEvent serverEvent)
        {
            switch (serverEvent.Type)
            {
                case "auth_ok":
                    IsConnected = true;
                    RaiseOnUi(() => Connected?.Invoke(serverEvent.OnlineUserIds ?? new List<int>()));
                    break;

                case "new_message" when serverEvent.Message is not null:
                    RaiseOnUi(() => MessageReceived?.Invoke(serverEvent.Message));
                    break;

                case "presence":
                    RaiseOnUi(() => PresenceChanged?.Invoke(serverEvent.UserId, serverEvent.Online));
                    break;

                case "online_list":
                    RaiseOnUi(() => PresenceListReceived?.Invoke(serverEvent.OnlineUserIds ?? new List<int>()));
                    break;

                case "typing":
                    RaiseOnUi(() => TypingReceived?.Invoke(serverEvent.UserId));
                    break;

                case "friends_changed":
                    RaiseOnUi(() => FriendsChanged?.Invoke());
                    break;

                case "error" when serverEvent.Error is not null:
                    RaiseOnUi(() => ServerError?.Invoke(serverEvent.Error));
                    break;
            }
        }

        private async Task SendPayloadAsync(object payload)
        {
            var socket = _socket;
            if (socket is null || socket.State != WebSocketState.Open)
                throw new InvalidOperationException("Spojenie so serverom nie je aktívne.");

            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);

            await _sendLock.WaitAsync();
            try
            {
                await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);
            }
            finally
            {
                _sendLock.Release();
            }
        }

        private static void RaiseOnUi(Action action)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.CheckAccess())
                action();
            else
                dispatcher.BeginInvoke(action);
        }

        /// <summary>Správa zo servera – jeden typ so všetkými možnými poľami.</summary>
        private class ServerEvent
        {
            public string Type { get; set; } = "";
            public List<int>? OnlineUserIds { get; set; }
            public ChatMessageDto? Message { get; set; }
            public int UserId { get; set; }
            public bool Online { get; set; }
            public string? Error { get; set; }
        }
    }
}
