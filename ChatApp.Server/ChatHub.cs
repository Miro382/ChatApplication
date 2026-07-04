using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace ChatApp.Server
{
    /// <summary>
    /// Správa od klienta – jeden JSON objekt na jeden WebSocket frame.
    /// Typy: "auth" (userId), "send_message" (toUserId, text), "notify_friends_changed" (toUserId).
    /// </summary>
    public class ClientMessage
    {
        public string Type { get; set; } = "";
        public int UserId { get; set; }
        public int ToUserId { get; set; }
        public string? Text { get; set; }
        public int Kind { get; set; } // 0 = text, 1 = GIF, 2 = súbor
    }

    public class FileMessagePayload
    {
        public string FileName { get; set; } = "";
        public long Size { get; set; }
        public string DataBase64 { get; set; } = "";
    }

    public class ClientConnection
    {
        private readonly SemaphoreSlim _sendLock = new(1, 1);

        public ClientConnection(int userId, string email, WebSocket socket)
        {
            UserId = userId;
            Email = email;
            Socket = socket;
        }

        public int UserId { get; }
        public string Email { get; }
        public WebSocket Socket { get; }

        // Zlyhanie odoslania sa ignoruje – mŕtve spojenie uprace jeho vlastný receive loop.
        public async Task SendAsync(object payload)
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(payload, ChatHub.JsonOptions);

            await _sendLock.WaitAsync();
            try
            {
                if (Socket.State == WebSocketState.Open)
                    await Socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);
            }
            catch
            {
            }
            finally
            {
                _sendLock.Release();
            }
        }
    }

    public class ChatHub
    {
        public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

        private const int KindText = 0;
        private const int KindGif = 1;
        private const int KindFile = 2;
        private const int MaxMessageLength = 2000;
        private const int MaxGifBase64Length = 4_500_000;   // ~3,3 MB GIF
        private const int MaxFileBytes = 5 * 1024 * 1024;
        private const int MaxFileBase64Length = 7_000_000;  // 5 MB po base64 narastie približne na 6,7 MB
        private const int MaxFrameBytes = 9 * 1024 * 1024;  // súbory/GIF prichádzajú ako base64 v jednom frame

        private readonly ConcurrentDictionary<int, ClientConnection> _clients = new();

        public async Task HandleConnectionAsync(WebSocket socket, CancellationToken abort)
        {
            ClientConnection? connection = null;
            try
            {
                await ServerDb.EnsureDatabaseAsync();

                // Prvá správa musí byť "auth". Server beží len na localhoste,
                // preto stačí overiť, že používateľ existuje (bez tokenov).
                var authMessage = await ReceiveAsync(socket, abort);
                if (authMessage is null || authMessage.Type != "auth")
                {
                    await CloseAsync(socket, "Očakávam auth správu.");
                    return;
                }

                var user = await ServerDb.GetUserAsync(authMessage.UserId);
                if (user is null)
                {
                    await CloseAsync(socket, "Neznámy používateľ.");
                    return;
                }

                connection = new ClientConnection(user.Id, user.Email, socket);
                _clients[user.Id] = connection; // nové pripojenie nahradí prípadné staré

                Log($"Pripojený: {user.Email} (id {user.Id}), online: {_clients.Count}");

                var friendIds = await ServerDb.GetFriendIdsAsync(user.Id);
                var onlineFriendIds = friendIds.Where(_clients.ContainsKey).ToList();

                await connection.SendAsync(new { type = "auth_ok", onlineUserIds = onlineFriendIds });
                await BroadcastPresenceAsync(user.Id, friendIds, online: true);

                await ReceiveLoopAsync(connection, abort);
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException)
            {
                // klient zmizol bez close handshake – bežná situácia
            }
            catch (Exception ex)
            {
                Log($"Chyba spojenia: {ex.Message}");
            }
            finally
            {
                if (connection is not null)
                    await CleanupAsync(connection);
            }
        }

        private async Task ReceiveLoopAsync(ClientConnection connection, CancellationToken abort)
        {
            while (true)
            {
                var message = await ReceiveAsync(connection.Socket, abort);
                if (message is null)
                    return;

                switch (message.Type)
                {
                    case "send_message":
                        await HandleSendMessageAsync(connection, message);
                        break;

                    case "typing":
                        if (_clients.TryGetValue(message.ToUserId, out var typingTarget))
                            await typingTarget.SendAsync(new { type = "typing", userId = connection.UserId });
                        break;

                    case "refresh_presence":
                    {
                        var friendIds = await ServerDb.GetFriendIdsAsync(connection.UserId);
                        var onlineIds = friendIds.Where(_clients.ContainsKey).ToList();
                        await connection.SendAsync(new { type = "online_list", onlineUserIds = onlineIds });
                        break;
                    }

                    case "notify_friends_changed":
                        if (_clients.TryGetValue(message.ToUserId, out var target))
                            await target.SendAsync(new { type = "friends_changed" });
                        break;

                    default:
                        await connection.SendAsync(new { type = "error", error = $"Neznámy typ správy: {message.Type}" });
                        break;
                }
            }
        }

        private async Task HandleSendMessageAsync(ClientConnection sender, ClientMessage message)
        {
            int kind = message.Kind switch
            {
                KindGif => KindGif,
                KindFile => KindFile,
                _ => KindText,
            };
            string text;

            if (kind == KindGif)
            {
                // GIF prichádza ako base64; "R0lGOD" je base64 hlavičky "GIF8"
                text = message.Text ?? "";
                if (text.Length == 0 || text.Length > MaxGifBase64Length || !text.StartsWith("R0lGOD"))
                {
                    await sender.SendAsync(new { type = "error", error = "Neplatný alebo príliš veľký GIF (max ~3 MB)." });
                    return;
                }
            }
            else if (kind == KindFile)
            {
                text = message.Text ?? "";
                if (!TryValidateFilePayload(text, out string? fileError, out string normalizedText))
                {
                    await sender.SendAsync(new { type = "error", error = fileError ?? "Neplatný súbor." });
                    return;
                }

                text = normalizedText;
            }
            else
            {
                text = (message.Text ?? "").Trim();
                if (text.Length == 0)
                    return;

                if (text.Length > MaxMessageLength)
                {
                    await sender.SendAsync(new { type = "error", error = $"Správa je príliš dlhá (max {MaxMessageLength} znakov)." });
                    return;
                }
            }

            if (!await ServerDb.AreFriendsAsync(sender.UserId, message.ToUserId))
            {
                await sender.SendAsync(new { type = "error", error = "Správy si môžeš posielať len s priateľmi." });
                return;
            }

            var (id, sentAt) = await ServerDb.InsertMessageAsync(sender.UserId, message.ToUserId, text, kind);

            var payload = new
            {
                type = "new_message",
                message = new { id, senderId = sender.UserId, recipientId = message.ToUserId, text, kind, sentAt },
            };

            await sender.SendAsync(payload); // echo odosielateľovi = potvrdenie so skutočným id a časom
            if (_clients.TryGetValue(message.ToUserId, out var recipient))
                await recipient.SendAsync(payload);

            Log($"Správa {sender.UserId} → {message.ToUserId} ({DescribeKind(kind, text)})");
        }

        private static bool TryValidateFilePayload(string text, out string? error, out string normalizedText)
        {
            error = null;
            normalizedText = "";

            if (string.IsNullOrWhiteSpace(text) || text.Length > MaxFileBase64Length + 512)
            {
                error = "Neplatný alebo príliš veľký súbor (max 5 MB).";
                return false;
            }

            FileMessagePayload? file;
            try
            {
                file = JsonSerializer.Deserialize<FileMessagePayload>(text, JsonOptions);
            }
            catch (JsonException)
            {
                error = "Neplatný súbor.";
                return false;
            }

            if (file is null)
            {
                error = "Neplatný súbor.";
                return false;
            }

            file.FileName = Path.GetFileName(file.FileName.Trim());
            if (file.FileName.Length == 0 || file.FileName.Length > 180)
            {
                error = "Neplatný názov súboru.";
                return false;
            }

            if (file.Size <= 0 || file.Size > MaxFileBytes || file.DataBase64.Length > MaxFileBase64Length)
            {
                error = "Súbor môže mať najviac 5 MB.";
                return false;
            }

            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(file.DataBase64);
            }
            catch (FormatException)
            {
                error = "Neplatný obsah súboru.";
                return false;
            }

            if (bytes.LongLength != file.Size)
            {
                error = "Veľkosť súboru nesedí.";
                return false;
            }

            normalizedText = JsonSerializer.Serialize(file, JsonOptions);
            return true;
        }

        private static string DescribeKind(int kind, string text)
            => kind switch
            {
                KindGif => "GIF",
                KindFile => "súbor",
                _ => $"{text.Length} znakov",
            };

        private async Task CleanupAsync(ClientConnection connection)
        {
            // odstráň len vtedy, ak toto pripojenie medzitým nenahradilo novšie od toho istého používateľa
            bool removed = _clients.TryGetValue(connection.UserId, out var current)
                           && ReferenceEquals(current, connection)
                           && _clients.TryRemove(connection.UserId, out _);

            if (!removed)
                return;

            Log($"Odpojený: {connection.Email} (id {connection.UserId}), online: {_clients.Count}");

            try
            {
                var friendIds = await ServerDb.GetFriendIdsAsync(connection.UserId);
                await BroadcastPresenceAsync(connection.UserId, friendIds, online: false);
            }
            catch
            {
                // databáza nedostupná pri odpájaní – presence sa opraví pri ďalšom pripojení
            }
        }

        private async Task BroadcastPresenceAsync(int userId, List<int> friendIds, bool online)
        {
            foreach (int friendId in friendIds)
            {
                if (_clients.TryGetValue(friendId, out var friend))
                    await friend.SendAsync(new { type = "presence", userId, online });
            }
        }

        private static async Task<ClientMessage?> ReceiveAsync(WebSocket socket, CancellationToken abort)
        {
            var buffer = new byte[8 * 1024];
            using var stream = new MemoryStream();

            while (true)
            {
                WebSocketReceiveResult result;
                try
                {
                    result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), abort);
                }
                catch (WebSocketException)
                {
                    return null;
                }

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    try { await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "", abort); } catch { }
                    return null;
                }

                stream.Write(buffer, 0, result.Count);
                if (stream.Length > MaxFrameBytes)
                    return null;

                if (result.EndOfMessage)
                    break;
            }

            try
            {
                return JsonSerializer.Deserialize<ClientMessage>(Encoding.UTF8.GetString(stream.ToArray()), JsonOptions);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static async Task CloseAsync(WebSocket socket, string reason)
        {
            try { await socket.CloseAsync(WebSocketCloseStatus.PolicyViolation, reason, CancellationToken.None); } catch { }
        }

        private static void Log(string message)
            => Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {message}");
    }
}
