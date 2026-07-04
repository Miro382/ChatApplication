namespace ChatApp.Source
{
    public static class MessageKind
    {
        public const int Text = 0;
        public const int Gif = 1; // Text obsahuje GIF ako base64
        public const int File = 2; // Text obsahuje JSON s názvom, veľkosťou a base64 obsahom
    }

    /// <summary>
    /// Jedna chatová správa – v tomto tvare ju posiela server cez WebSocket
    /// aj načítava klient z databázy (história).
    /// </summary>
    public class ChatMessageDto
    {
        public int Id { get; set; }
        public int SenderId { get; set; }
        public int RecipientId { get; set; }
        public string Text { get; set; } = "";
        public int Kind { get; set; } = MessageKind.Text;
        public DateTime SentAt { get; set; }
    }
}
