using MySqlConnector;

namespace ChatApp.Source
{
    public static class UserRepository
    {
        /// <summary>
        /// Zaregistruje nového používateľa. Pri obsadenom emaile vyhodí <see cref="EmailAlreadyRegisteredException"/>.
        /// </summary>
        public static async Task<User> RegisterAsync(string email, string password)
        {
            email = NormalizeEmail(email);
            await DatabaseWorker.EnsureDatabaseAsync();

            string passwordHash = await Task.Run(() => PasswordHasher.Hash(password));

            try
            {
                await using var connection = await DatabaseWorker.GetConnectionAsync();
                await using var command = new MySqlCommand(
                    "INSERT INTO users (email, password_hash) VALUES (@email, @hash);", connection);
                command.Parameters.AddWithValue("@email", email);
                command.Parameters.AddWithValue("@hash", passwordHash);
                await command.ExecuteNonQueryAsync();

                return new User((int)command.LastInsertedId, email, DateTime.UtcNow);
            }
            catch (MySqlException ex) when (ex.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
            {
                throw new EmailAlreadyRegisteredException();
            }
        }

        /// <summary>
        /// Overí prihlasovacie údaje. Vráti používateľa, alebo null pri nesprávnom emaile/hesle.
        /// </summary>
        public static async Task<User?> LoginAsync(string email, string password)
        {
            email = NormalizeEmail(email);
            await DatabaseWorker.EnsureDatabaseAsync();

            User? user = null;
            string? storedHash = null;

            await using (var connection = await DatabaseWorker.GetConnectionAsync())
            {
                await using var command = new MySqlCommand(
                    "SELECT id, email, password_hash, created_at FROM users WHERE email = @email LIMIT 1;", connection);
                command.Parameters.AddWithValue("@email", email);

                await using var reader = await command.ExecuteReaderAsync();
                if (await reader.ReadAsync())
                {
                    user = new User(reader.GetInt32(0), reader.GetString(1), reader.GetDateTime(3));
                    storedHash = reader.GetString(2);
                }
            }

            if (user is null || storedHash is null)
                return null;

            bool passwordOk = await Task.Run(() => PasswordHasher.Verify(password, storedHash));
            return passwordOk ? user : null;
        }

        private static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();
    }

    public class EmailAlreadyRegisteredException : Exception
    {
        public EmailAlreadyRegisteredException() : base("Účet s týmto emailom už existuje.") { }
    }
}
