using MySqlConnector;

namespace ChatApp.Source
{
    public static class DatabaseWorker
    {
        private const string ConnectionString =
            "Server=localhost;Port=3306;Database=wpf_local;User ID=wpfuser;Password=wpfpass;SslMode=None;";

        private static bool _schemaEnsured;

        public static async Task<MySqlConnection> GetConnectionAsync()
        {
            var connection = new MySqlConnection(ConnectionString);
            await connection.OpenAsync();
            return connection;
        }

        // Rovnaká schéma je aj v ChatApp.Server (ServerDb) – CREATE IF NOT EXISTS je idempotentné.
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

        /// <summary>
        /// Vytvorí potrebné tabuľky, ak ešte neexistujú.
        /// Volá sa pred prvou prácou s databázou, po úspechu sa už neopakuje.
        /// </summary>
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
    }
}
