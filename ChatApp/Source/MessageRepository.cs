using MySqlConnector;

namespace ChatApp.Source
{
    public static class MessageRepository
    {
        /// <summary>
        /// Posledných N správ konverzácie medzi dvoma používateľmi, zoradené od najstaršej.
        /// Nové správy prichádzajú real-time cez WebSocket, toto je len história.
        /// </summary>
        public static async Task<List<ChatMessageDto>> GetConversationAsync(int selfId, int otherId, int limit = 200)
        {
            await DatabaseWorker.EnsureDatabaseAsync();

            var messages = new List<ChatMessageDto>();

            await using var connection = await DatabaseWorker.GetConnectionAsync();
            await using var command = new MySqlCommand(
                """
                SELECT id, sender_id, recipient_id, body, kind, created_at
                FROM (
                    SELECT id, sender_id, recipient_id, body, kind, created_at
                    FROM messages
                    WHERE (sender_id = @self AND recipient_id = @other)
                       OR (sender_id = @other AND recipient_id = @self)
                    ORDER BY id DESC
                    LIMIT @limit
                ) latest
                ORDER BY id ASC;
                """, connection);
            command.Parameters.AddWithValue("@self", selfId);
            command.Parameters.AddWithValue("@other", otherId);
            command.Parameters.AddWithValue("@limit", limit);

            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                messages.Add(new ChatMessageDto
                {
                    Id = reader.GetInt32(0),
                    SenderId = reader.GetInt32(1),
                    RecipientId = reader.GetInt32(2),
                    Text = reader.GetString(3),
                    Kind = reader.GetInt32(4),
                    SentAt = reader.GetDateTime(5),
                });
            }

            return messages;
        }
    }
}
