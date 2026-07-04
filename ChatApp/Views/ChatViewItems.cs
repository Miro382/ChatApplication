using ChatApp.Source;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows.Media.Imaging;

namespace ChatApp.Views
{
    /// <summary>Priateľ v bočnom zozname – online stav a neprečítané správy sa menia za behu.</summary>
    public class FriendItem : INotifyPropertyChanged
    {
        private bool _isOnline;
        private bool _hasUnread;

        public int UserId { get; init; }
        public string Email { get; init; } = "";

        public bool IsOnline
        {
            get => _isOnline;
            set
            {
                if (_isOnline == value)
                    return;

                _isOnline = value;
                OnPropertyChanged(nameof(IsOnline));
                OnPropertyChanged(nameof(StatusText));
            }
        }

        public string StatusText => IsOnline ? "online" : "offline";

        public bool HasUnread
        {
            get => _hasUnread;
            set { if (_hasUnread != value) { _hasUnread = value; OnPropertyChanged(nameof(HasUnread)); } }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public class RequestItem
    {
        public int FriendshipId { get; init; }
        public int OtherUserId { get; init; }
        public string Email { get; init; } = "";
    }

    public class SearchResultItem
    {
        public int UserId { get; init; }
        public string Email { get; init; } = "";
        public string ActionText { get; init; } = "";
        public bool CanAdd { get; init; }

        public static SearchResultItem From(UserSearchResult result) => result.Relationship switch
        {
            RelationshipKind.Friends => new SearchResultItem { UserId = result.UserId, Email = result.Email, ActionText = "Priatelia ✓", CanAdd = false },
            RelationshipKind.OutgoingPending => new SearchResultItem { UserId = result.UserId, Email = result.Email, ActionText = "Odoslaná", CanAdd = false },
            RelationshipKind.IncomingPending => new SearchResultItem { UserId = result.UserId, Email = result.Email, ActionText = "Prijať", CanAdd = true },
            _ => new SearchResultItem { UserId = result.UserId, Email = result.Email, ActionText = "Pridať", CanAdd = true },
        };
    }

    /// <summary>Oddeľovač dní v konverzácii („dnes“, „včera“, dátum).</summary>
    public class DaySeparatorItem
    {
        public string Label { get; init; } = "";

        public static DaySeparatorItem For(DateTime day)
        {
            var today = DateTime.Today;
            string label = day == today ? "dnes"
                : day == today.AddDays(-1) ? "včera"
                : day.ToString("d. MMMM yyyy");
            return new DaySeparatorItem { Label = label };
        }
    }

    public class MessageItem
    {
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

        public string Text { get; set; } = "";
        public string Time { get; set; } = "";
        public string FullTime { get; set; } = "";
        public bool IsMine { get; set; }
        public bool IsGif { get; set; }
        public bool IsFile { get; set; }
        public BitmapImage? GifSource { get; set; }
        public string FileName { get; set; } = "";
        public string FileSizeText { get; set; } = "";
        public byte[]? FileBytes { get; set; }

        public static MessageItem From(ChatMessageDto message, int myUserId)
        {
            var item = new MessageItem
            {
                Time = message.SentAt.ToString("HH:mm"),
                FullTime = $"Odoslané {message.SentAt:d. M. yyyy 'o' HH:mm:ss}",
                IsMine = message.SenderId == myUserId,
            };

            if (message.Kind == MessageKind.Gif)
            {
                try
                {
                    item.GifSource = LoadGif(Convert.FromBase64String(message.Text));
                    item.IsGif = true;
                }
                catch
                {
                    item.Text = "(GIF sa nepodarilo načítať)";
                }
            }
            else if (message.Kind == MessageKind.File)
            {
                try
                {
                    var file = JsonSerializer.Deserialize<FileMessagePayload>(message.Text, JsonOptions);
                    if (file is null)
                        throw new JsonException();

                    item.FileName = Path.GetFileName(file.FileName);
                    item.FileBytes = Convert.FromBase64String(file.DataBase64);
                    item.FileSizeText = FormatFileSize(file.Size);
                    item.IsFile = true;
                }
                catch
                {
                    item.Text = "(Súbor sa nepodarilo načítať)";
                }
            }
            else
            {
                item.Text = message.Text;
            }

            return item;
        }

        private static BitmapImage LoadGif(byte[] bytes)
        {
            // stream musí ostať otvorený – WpfAnimatedGif z neho číta jednotlivé snímky
            var stream = new MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            return image;
        }

        private static string FormatFileSize(long bytes)
        {
            if (bytes < 1024)
                return $"{bytes} B";
            if (bytes < 1024 * 1024)
                return $"{bytes / 1024.0:0.#} KB";

            return $"{bytes / 1024.0 / 1024.0:0.##} MB";
        }

        private sealed class FileMessagePayload
        {
            public string FileName { get; set; } = "";
            public long Size { get; set; }
            public string DataBase64 { get; set; } = "";
        }
    }
}
