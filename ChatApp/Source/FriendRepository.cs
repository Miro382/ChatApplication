using MySqlConnector;

namespace ChatApp.Source
{
    public enum FriendRequestResult
    {
        RequestSent,
        AutoAccepted,      // protistrana už žiadala nás, takže sme rovno priatelia
        AlreadyRequested,
        AlreadyFriends,
    }

    public enum RelationshipKind
    {
        None,
        OutgoingPending,
        IncomingPending,
        Friends,
    }

    public sealed record UserSearchResult(int UserId, string Email, RelationshipKind Relationship);

    public sealed record PendingRequest(int FriendshipId, int OtherUserId, string OtherEmail, bool Incoming);

    public static class FriendRepository
    {
        private const int StatusPending = 0;
        private const int StatusAccepted = 1;

        /// <summary>Vyhľadá používateľov podľa časti emailu (bez seba) vrátane stavu priateľstva.</summary>
        public static async Task<List<UserSearchResult>> SearchUsersAsync(string query, int selfId, int limit = 10)
        {
            await DatabaseWorker.EnsureDatabaseAsync();

            var users = new List<(int Id, string Email)>();

            await using var connection = await DatabaseWorker.GetConnectionAsync();

            await using (var command = new MySqlCommand(
                "SELECT id, email FROM users WHERE email LIKE @query AND id <> @self ORDER BY email LIMIT @limit;",
                connection))
            {
                command.Parameters.AddWithValue("@query", $"%{query}%");
                command.Parameters.AddWithValue("@self", selfId);
                command.Parameters.AddWithValue("@limit", limit);

                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    users.Add((reader.GetInt32(0), reader.GetString(1)));
            }

            if (users.Count == 0)
                return new List<UserSearchResult>();

            // všetky moje vzťahy naraz, stav sa vyhodnotí v pamäti
            var relationships = new Dictionary<int, RelationshipKind>();
            await using (var command = new MySqlCommand(
                "SELECT requester_id, addressee_id, status FROM friendships WHERE requester_id = @self OR addressee_id = @self;",
                connection))
            {
                command.Parameters.AddWithValue("@self", selfId);

                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    int requesterId = reader.GetInt32(0);
                    int addresseeId = reader.GetInt32(1);
                    int status = reader.GetInt32(2);

                    int otherId = requesterId == selfId ? addresseeId : requesterId;
                    relationships[otherId] = status == StatusAccepted
                        ? RelationshipKind.Friends
                        : requesterId == selfId ? RelationshipKind.OutgoingPending : RelationshipKind.IncomingPending;
                }
            }

            return users
                .Select(u => new UserSearchResult(u.Id, u.Email, relationships.GetValueOrDefault(u.Id, RelationshipKind.None)))
                .ToList();
        }

        /// <summary>
        /// Pošle žiadosť o priateľstvo. Ak už protistrana žiadala nás, žiadosť sa rovno prijme.
        /// </summary>
        public static async Task<FriendRequestResult> SendFriendRequestAsync(int selfId, int otherId)
        {
            await DatabaseWorker.EnsureDatabaseAsync();
            await using var connection = await DatabaseWorker.GetConnectionAsync();

            await using (var check = new MySqlCommand(
                """
                SELECT id, requester_id, status FROM friendships
                WHERE (requester_id = @self AND addressee_id = @other)
                   OR (requester_id = @other AND addressee_id = @self)
                LIMIT 1;
                """, connection))
            {
                check.Parameters.AddWithValue("@self", selfId);
                check.Parameters.AddWithValue("@other", otherId);

                await using var reader = await check.ExecuteReaderAsync();
                if (await reader.ReadAsync())
                {
                    int friendshipId = reader.GetInt32(0);
                    int requesterId = reader.GetInt32(1);
                    int status = reader.GetInt32(2);
                    await reader.CloseAsync();

                    if (status == StatusAccepted)
                        return FriendRequestResult.AlreadyFriends;
                    if (requesterId == selfId)
                        return FriendRequestResult.AlreadyRequested;

                    // oni žiadali nás → prijmi
                    await using var accept = new MySqlCommand(
                        "UPDATE friendships SET status = @accepted WHERE id = @id;", connection);
                    accept.Parameters.AddWithValue("@accepted", StatusAccepted);
                    accept.Parameters.AddWithValue("@id", friendshipId);
                    await accept.ExecuteNonQueryAsync();
                    return FriendRequestResult.AutoAccepted;
                }
            }

            await using var insert = new MySqlCommand(
                "INSERT INTO friendships (requester_id, addressee_id, status) VALUES (@self, @other, @pending);",
                connection);
            insert.Parameters.AddWithValue("@self", selfId);
            insert.Parameters.AddWithValue("@other", otherId);
            insert.Parameters.AddWithValue("@pending", StatusPending);
            await insert.ExecuteNonQueryAsync();

            return FriendRequestResult.RequestSent;
        }

        public static async Task<List<User>> GetFriendsAsync(int selfId)
        {
            await DatabaseWorker.EnsureDatabaseAsync();

            var friends = new List<User>();

            await using var connection = await DatabaseWorker.GetConnectionAsync();
            await using var command = new MySqlCommand(
                """
                SELECT u.id, u.email, u.created_at
                FROM friendships f
                JOIN users u ON u.id = IF(f.requester_id = @self, f.addressee_id, f.requester_id)
                WHERE (f.requester_id = @self OR f.addressee_id = @self) AND f.status = @accepted
                ORDER BY u.email;
                """, connection);
            command.Parameters.AddWithValue("@self", selfId);
            command.Parameters.AddWithValue("@accepted", StatusAccepted);

            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                friends.Add(new User(reader.GetInt32(0), reader.GetString(1), reader.GetDateTime(2)));

            return friends;
        }

        /// <summary>Nevybavené žiadosti – prijaté (Incoming = true) aj odoslané.</summary>
        public static async Task<List<PendingRequest>> GetPendingRequestsAsync(int selfId)
        {
            await DatabaseWorker.EnsureDatabaseAsync();

            var requests = new List<PendingRequest>();

            await using var connection = await DatabaseWorker.GetConnectionAsync();
            await using var command = new MySqlCommand(
                """
                SELECT f.id, f.requester_id, u.id, u.email
                FROM friendships f
                JOIN users u ON u.id = IF(f.requester_id = @self, f.addressee_id, f.requester_id)
                WHERE (f.requester_id = @self OR f.addressee_id = @self) AND f.status = @pending
                ORDER BY f.id DESC;
                """, connection);
            command.Parameters.AddWithValue("@self", selfId);
            command.Parameters.AddWithValue("@pending", StatusPending);

            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                int requesterId = reader.GetInt32(1);
                requests.Add(new PendingRequest(
                    FriendshipId: reader.GetInt32(0),
                    OtherUserId: reader.GetInt32(2),
                    OtherEmail: reader.GetString(3),
                    Incoming: requesterId != selfId));
            }

            return requests;
        }

        /// <summary>Prijme žiadosť – iba ak je adresovaná mne.</summary>
        public static async Task<bool> AcceptRequestAsync(int friendshipId, int selfId)
        {
            await using var connection = await DatabaseWorker.GetConnectionAsync();
            await using var command = new MySqlCommand(
                "UPDATE friendships SET status = @accepted WHERE id = @id AND addressee_id = @self AND status = @pending;",
                connection);
            command.Parameters.AddWithValue("@accepted", StatusAccepted);
            command.Parameters.AddWithValue("@id", friendshipId);
            command.Parameters.AddWithValue("@self", selfId);
            command.Parameters.AddWithValue("@pending", StatusPending);

            return await command.ExecuteNonQueryAsync() > 0;
        }

        /// <summary>Odmietne prijatú žiadosť alebo zruší vlastnú odoslanú (zmaže záznam).</summary>
        public static async Task<bool> DeclineRequestAsync(int friendshipId, int selfId)
        {
            await using var connection = await DatabaseWorker.GetConnectionAsync();
            await using var command = new MySqlCommand(
                "DELETE FROM friendships WHERE id = @id AND (addressee_id = @self OR requester_id = @self) AND status = @pending;",
                connection);
            command.Parameters.AddWithValue("@id", friendshipId);
            command.Parameters.AddWithValue("@self", selfId);
            command.Parameters.AddWithValue("@pending", StatusPending);

            return await command.ExecuteNonQueryAsync() > 0;
        }
    }
}
