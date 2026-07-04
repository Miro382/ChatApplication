using MySqlConnector;

namespace ChatApp.Server
{
    public sealed record ServerUser(int Id, string Email);

    public static class ServerDb
    {
        private const string ConnectionString =
            "Server=localhost;Port=3306;Database=wpf_local;User ID=wpfuser;Password=wpfpass;SslMode=None;";

        private static bool _schemaEnsured;

        // Rovnaká schéma ako v klientovi (DatabaseWorker) – CREATE IF NOT EXISTS je idempotentné,
        // takže je jedno, kto sa k databáze dostane prvý.
        private static readonly string[] SchemaStatements =
        {
            """
            CREATE TABLE IF NOT EXISTS users (
                id INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
                email VARCHAR(255) NOT NULL,
                password_hash VARCHAR(500) NOT NULL,
                created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
                UNIQUE KEY uq_users_email (email)
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
            """,
            """
            CREATE TABLE IF NOT EXISTS friendships (
                id INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
                requester_id INT NOT NULL,
                addressee_id INT NOT NULL,
                status TINYINT NOT NULL DEFAULT 0,
                created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
                UNIQUE KEY uq_friendship_pair (requester_id, addressee_id),
                CONSTRAINT fk_friendships_requester FOREIGN KEY (requester_id) REFERENCES users(id) ON DELETE CASCADE,
                CONSTRAINT fk_friendships_addressee FOREIGN KEY (addressee_id) REFERENCES users(id) ON DELETE CASCADE
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
            """,
            """
            CREATE TABLE IF NOT EXISTS messages (
                id INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
                sender_id INT NOT NULL,
                recipient_id INT NOT NULL,
                body MEDIUMTEXT NOT NULL,
                kind TINYINT NOT NULL DEFAULT 0,
                created_at DATETIME(3) NOT NULL DEFAULT CURRENT_TIMESTAMP(3),
                KEY ix_messages_pair (sender_id, recipient_id, id),
                KEY ix_messages_pair_reverse (recipient_id, sender_id, id),
                CONSTRAINT fk_messages_sender FOREIGN KEY (sender_id) REFERENCES users(id) ON DELETE CASCADE,
                CONSTRAINT fk_messages_recipient FOREIGN KEY (recipient_id) REFERENCES users(id) ON DELETE CASCADE
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
            """,
        };

        public static async Task<MySqlConnection> GetConnectionAsync()
        {
            var connection = new MySqlConnection(ConnectionString);
            await connection.OpenAsync();
            return connection;
        }

        public static async Task EnsureDatabaseAsync()
        {
            if (_schemaEnsured)
                return;

            await using var connection = await GetConnectionAsync();
            foreach (var sql in SchemaStatements)
            {
                await using var command = new MySqlCommand(sql, connection);
                await command.ExecuteNonQueryAsync();
            }

            await MigrateMessagesTableAsync(connection);

            _schemaEnsured = true;
        }

        // Staršia verzia tabuľky messages nemá stĺpec kind (GIF správy) – dorob ho.
        private static async Task MigrateMessagesTableAsync(MySqlConnection connection)
        {
            await using (var check = new MySqlCommand(
                """
                SELECT COUNT(*) FROM information_schema.COLUMNS
                WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'messages' AND COLUMN_NAME = 'kind';
                """, connection))
            {
                if (Convert.ToInt64(await check.ExecuteScalarAsync()) > 0)
                    return;
            }

            await using var alter = new MySqlCommand(
                "ALTER TABLE messages ADD COLUMN kind TINYINT NOT NULL DEFAULT 0, MODIFY body MEDIUMTEXT NOT NULL;",
                connection);
            await alter.ExecuteNonQueryAsync();
        }

        public static async Task<ServerUser?> GetUserAsync(int userId)
        {
            await using var connection = await GetConnectionAsync();
            await using var command = new MySqlCommand(
                "SELECT id, email FROM users WHERE id = @id LIMIT 1;", connection);
            command.Parameters.AddWithValue("@id", userId);

            await using var reader = await command.ExecuteReaderAsync();
            if (await reader.ReadAsync())
                return new ServerUser(reader.GetInt32(0), reader.GetString(1));

            return null;
        }

        public static async Task<List<int>> GetFriendIdsAsync(int userId)
        {
            var ids = new List<int>();

            await using var connection = await GetConnectionAsync();
            await using var command = new MySqlCommand(
                """
                SELECT IF(requester_id = @me, addressee_id, requester_id)
                FROM friendships
                WHERE (requester_id = @me OR addressee_id = @me) AND status = 1;
                """, connection);
            command.Parameters.AddWithValue("@me", userId);

            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                ids.Add(reader.GetInt32(0));

            return ids;
        }

        public static async Task<bool> AreFriendsAsync(int userA, int userB)
        {
            await using var connection = await GetConnectionAsync();
            await using var command = new MySqlCommand(
                """
                SELECT COUNT(*)
                FROM friendships
                WHERE ((requester_id = @a AND addressee_id = @b) OR (requester_id = @b AND addressee_id = @a))
                  AND status = 1;
                """, connection);
            command.Parameters.AddWithValue("@a", userA);
            command.Parameters.AddWithValue("@b", userB);

            return Convert.ToInt64(await command.ExecuteScalarAsync()) > 0;
        }

        public static async Task<(int Id, DateTime SentAt)> InsertMessageAsync(int senderId, int recipientId, string text, int kind)
        {
            var sentAt = DateTime.Now;

            await using var connection = await GetConnectionAsync();
            await using var command = new MySqlCommand(
                "INSERT INTO messages (sender_id, recipient_id, body, kind, created_at) VALUES (@sender, @recipient, @body, @kind, @sentAt);",
                connection);
            command.Parameters.AddWithValue("@sender", senderId);
            command.Parameters.AddWithValue("@recipient", recipientId);
            command.Parameters.AddWithValue("@body", text);
            command.Parameters.AddWithValue("@kind", kind);
            command.Parameters.AddWithValue("@sentAt", sentAt);
            await command.ExecuteNonQueryAsync();

            return ((int)command.LastInsertedId, sentAt);
        }
    }
}
