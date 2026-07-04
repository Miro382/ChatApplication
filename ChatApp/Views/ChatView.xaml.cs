using ChatApp.Source;
using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using EmojiTextBlock = Emoji.Wpf.TextBlock;

namespace ChatApp.Views
{
    /// <summary>
    /// Hlavná chatová obrazovka – zoznam priateľov, žiadosti, vyhľadávanie
    /// a real-time konverzácia cez WebSocket.
    /// </summary>
    public partial class ChatView : UserControl
    {
        private static readonly string[] Emojis =
        {
            "😀", "😁", "😂", "🤣", "😉", "😊", "😍", "😘", "😎", "🤔",
            "😅", "😢", "😭", "😡", "🥳", "😴", "🤯", "🙈", "👍", "👎",
            "👋", "🙏", "👏", "💪", "❤️", "💔", "🔥", "🎉", "✅", "❌",
            "💯", "⚽",
        };

        private const long MaxGifBytes = 3 * 1024 * 1024;
        private const long MaxFileBytes = 5 * 1024 * 1024;
        private const double CompactLayoutWidth = 760;
        private static readonly TimeSpan TypingSendThrottle = TimeSpan.FromSeconds(2);

        private static readonly Brush OnlineBrush = new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E));
        private static readonly Brush OfflineBrush = new SolidColorBrush(Color.FromRgb(0xD1, 0xD5, 0xDB));
        private static readonly Brush ConnErrorBrush = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));

        private readonly int _myId;
        private readonly ChatSocketClient _client = null!; // null len v režime XAML designera
        private readonly ObservableCollection<FriendItem> _friends = new();
        private readonly ObservableCollection<MessageItem> _messages = new();
        private readonly HashSet<int> _onlineIds = new();
        private readonly DispatcherTimer _fallbackRefresh = new() { Interval = TimeSpan.FromSeconds(30) };
        private readonly DispatcherTimer _typingHideTimer = new() { Interval = TimeSpan.FromSeconds(2.5) };
        private DateTime _lastTypingSentUtc = DateTime.MinValue;
        private int? _typingUserId;
        private bool _compactLayout;
        private FriendItem? _selectedFriend;

        public ChatView()
        {
            InitializeComponent();

            if (DesignerProperties.GetIsInDesignMode(this))
                return;

            var user = Session.CurrentUser!; // ChatView existuje len po prihlásení
            _myId = user.Id;
            UserEmailText.Text = user.Email;

            FriendsList.ItemsSource = _friends;
            MessagesList.ItemsSource = _messages;
            BuildEmojiPicker();

            // keby server ešte/už nebežal, skús ho naštartovať
            _ = ServerLauncher.EnsureServerRunningAsync();

            _client = new ChatSocketClient(_myId);
            _client.Connected += OnConnected;
            _client.Disconnected += OnDisconnected;
            _client.MessageReceived += OnMessageReceived;
            _client.PresenceChanged += OnPresenceChanged;
            _client.PresenceListReceived += OnPresenceListReceived;
            _client.TypingReceived += OnTypingReceived;
            _client.FriendsChanged += OnFriendsChangedRemotely;
            _client.ServerError += ShowInputHint;
            _client.Start();

            // poistka pre prípad výpadku WebSocketu – žiadosti a priatelia sa čítajú z databázy
            _fallbackRefresh.Tick += async (_, _) => await RefreshFriendsAndRequestsAsync();
            _fallbackRefresh.Start();
            _typingHideTimer.Tick += (_, _) => HideTypingIndicator();

            Loaded += async (_, _) =>
            {
                ApplyResponsiveLayout();
                await RefreshFriendsAndRequestsAsync();
            };
            Unloaded += (_, _) =>
            {
                _fallbackRefresh.Stop();
                _typingHideTimer.Stop();
                _client.Stop();
            };
        }

        private MainWindow Main => (MainWindow)Window.GetWindow(this)!;

        private void ChatView_SizeChanged(object sender, SizeChangedEventArgs e) => ApplyResponsiveLayout();

        private void ApplyResponsiveLayout()
        {
            if (DesignerProperties.GetIsInDesignMode(this) || FriendsColumn is null)
                return;

            bool compact = ActualWidth > 0 && ActualWidth < CompactLayoutWidth;
            _compactLayout = compact;

            UserEmailText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            ConnStatusText.Visibility = ActualWidth > 0 && ActualWidth < 560
                ? Visibility.Collapsed
                : Visibility.Visible;

            if (compact)
            {
                bool showingConversation = _selectedFriend is not null;

                FriendsColumn.MinWidth = showingConversation ? 0 : 260;
                FriendsColumn.MaxWidth = double.PositiveInfinity;
                FriendsColumn.Width = showingConversation ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
                ConversationColumn.Width = showingConversation ? new GridLength(1, GridUnitType.Star) : new GridLength(0);

                SidebarPanel.Visibility = showingConversation ? Visibility.Collapsed : Visibility.Visible;
                ConversationHost.Visibility = showingConversation ? Visibility.Visible : Visibility.Collapsed;
                ConversationHost.Margin = new Thickness(0);
                BackToFriendsButton.Visibility = showingConversation ? Visibility.Visible : Visibility.Collapsed;

                SendButton.Content = ">";
                SendButton.Padding = new Thickness(12, 10, 12, 10);
            }
            else
            {
                FriendsColumn.MinWidth = 260;
                FriendsColumn.MaxWidth = 340;
                FriendsColumn.Width = new GridLength(300);
                ConversationColumn.Width = new GridLength(1, GridUnitType.Star);

                SidebarPanel.Visibility = Visibility.Visible;
                ConversationHost.Visibility = Visibility.Visible;
                ConversationHost.Margin = new Thickness(12, 0, 0, 0);
                BackToFriendsButton.Visibility = Visibility.Collapsed;

                SendButton.Content = "Odoslať";
                SendButton.Padding = new Thickness(18, 10, 18, 10);
            }
        }

        private void Logout_Click(object sender, RoutedEventArgs e)
        {
            _client.Stop();
            Session.SignOut();
            Main.ShowWelcome();
        }

        private void BackToFriends_Click(object sender, RoutedEventArgs e) => CloseConversation();

        // ===== WebSocket udalosti (už na UI vlákne) =====

        private async void OnConnected(List<int> onlineFriendIds)
        {
            ConnDot.Fill = OnlineBrush;
            ConnStatusText.Text = "Pripojené";

            ApplyOnlineIds(onlineFriendIds);

            // počas výpadku sa mohlo čokoľvek zmeniť – doťahaj dáta
            await RefreshFriendsAndRequestsAsync();
            if (_selectedFriend is not null)
                await LoadConversationAsync(_selectedFriend);
        }

        private void OnDisconnected()
        {
            ConnDot.Fill = ConnErrorBrush;
            ConnStatusText.Text = "Server nedostupný, pripájam sa…";

            _typingHideTimer.Stop();
            _typingUserId = null;
            _onlineIds.Clear();
            foreach (var friend in _friends)
                friend.IsOnline = false;
            UpdateConversationHeader();
        }

        private void OnMessageReceived(ChatMessageDto message)
        {
            int otherId = message.SenderId == _myId ? message.RecipientId : message.SenderId;

            if (_selectedFriend?.UserId == otherId)
            {
                if (message.SenderId != _myId)
                    HideTypingIndicator();

                _messages.Add(MessageItem.From(message, _myId));
                ScrollMessagesToEnd();
            }
            else if (message.SenderId != _myId)
            {
                var friend = _friends.FirstOrDefault(f => f.UserId == message.SenderId);
                if (friend is not null)
                    friend.HasUnread = true;
            }
        }

        private void OnPresenceChanged(int userId, bool online)
        {
            if (online)
                _onlineIds.Add(userId);
            else
                _onlineIds.Remove(userId);

            var friend = _friends.FirstOrDefault(f => f.UserId == userId);
            if (friend is not null)
                friend.IsOnline = online;

            if (_selectedFriend?.UserId == userId)
                UpdateConversationHeader();
        }

        private void OnPresenceListReceived(List<int> onlineFriendIds) => ApplyOnlineIds(onlineFriendIds);

        private void ApplyOnlineIds(List<int> onlineFriendIds)
        {
            _onlineIds.Clear();
            _onlineIds.UnionWith(onlineFriendIds);

            foreach (var friend in _friends)
                friend.IsOnline = _onlineIds.Contains(friend.UserId);

            UpdateConversationHeader();
        }

        private void OnTypingReceived(int userId)
        {
            if (_selectedFriend?.UserId != userId)
                return;

            _typingUserId = userId;
            _typingHideTimer.Stop();
            _typingHideTimer.Start();
            UpdateConversationHeader();
        }

        private async void OnFriendsChangedRemotely() => await RefreshFriendsAndRequestsAsync();

        // ===== Priatelia a žiadosti =====

        private async Task RefreshFriendsAndRequestsAsync()
        {
            try
            {
                var friends = await FriendRepository.GetFriendsAsync(_myId);
                var requests = await FriendRepository.GetPendingRequestsAsync(_myId);

                var previous = _friends.ToDictionary(f => f.UserId);
                _friends.Clear();
                foreach (var friend in friends)
                {
                    var item = new FriendItem { UserId = friend.Id, Email = friend.Email };
                    item.IsOnline = _onlineIds.Contains(friend.Id);
                    if (previous.TryGetValue(friend.Id, out var old))
                        item.HasUnread = old.HasUnread;
                    _friends.Add(item);
                }

                NoFriendsText.Text = "Zatiaľ nemáš priateľov. Klikni na „＋ Pridať“ a vyhľadaj ich podľa emailu.";
                NoFriendsText.Visibility = _friends.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

                var incoming = requests.Where(r => r.Incoming)
                    .Select(r => new RequestItem { FriendshipId = r.FriendshipId, OtherUserId = r.OtherUserId, Email = r.OtherEmail })
                    .ToList();
                var outgoing = requests.Where(r => !r.Incoming)
                    .Select(r => new RequestItem { FriendshipId = r.FriendshipId, OtherUserId = r.OtherUserId, Email = r.OtherEmail })
                    .ToList();

                IncomingList.ItemsSource = incoming;
                OutgoingList.ItemsSource = outgoing;
                IncomingHeader.Visibility = incoming.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                OutgoingHeader.Visibility = outgoing.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                RequestsSection.Visibility = requests.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

                // obnov výber – priateľstvo mohlo medzitým zaniknúť
                if (_selectedFriend is not null)
                {
                    var selectedAgain = _friends.FirstOrDefault(f => f.UserId == _selectedFriend.UserId);
                    if (selectedAgain is not null)
                        FriendsList.SelectedItem = selectedAgain;
                    else
                        CloseConversation();
                }

                await RequestPresenceRefreshAsync();
            }
            catch (Exception)
            {
                NoFriendsText.Text = "Nepodarilo sa načítať priateľov – skontroluj, či beží MySQL.";
                NoFriendsText.Visibility = Visibility.Visible;
            }
        }

        private async Task RequestPresenceRefreshAsync()
        {
            if (!_client.IsConnected)
                return;

            try { await _client.RequestPresenceAsync(); }
            catch { /* spojenie sa mohlo medzičasom odpojiť; reconnect pošle nový auth_ok */ }
        }

        private void AddFriendToggle_Click(object sender, RoutedEventArgs e)
        {
            bool show = AddFriendPanel.Visibility != Visibility.Visible;
            AddFriendPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            AddFriendToggle.Content = show ? "Zavrieť" : "＋ Pridať";
            if (show)
                SearchBox.Focus();
        }

        private async void SearchButton_Click(object sender, RoutedEventArgs e) => await SearchUsersAsync();

        private async void SearchBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await SearchUsersAsync();
            }
        }

        private async Task SearchUsersAsync()
        {
            string query = SearchBox.Text.Trim();
            SearchResultsList.ItemsSource = null;

            if (query.Length < 3)
            {
                ShowSearchStatus("Zadaj aspoň 3 znaky z emailu.");
                return;
            }

            try
            {
                var results = await FriendRepository.SearchUsersAsync(query, _myId);
                SearchResultsList.ItemsSource = results.Select(SearchResultItem.From).ToList();

                if (results.Count == 0)
                    ShowSearchStatus("Nenašiel sa žiadny používateľ.");
                else
                    SearchStatusText.Visibility = Visibility.Collapsed;
            }
            catch (Exception)
            {
                ShowSearchStatus("Vyhľadávanie zlyhalo – skontroluj, či beží MySQL.");
            }
        }

        private void ShowSearchStatus(string message)
        {
            SearchStatusText.Text = message;
            SearchStatusText.Visibility = Visibility.Visible;
        }

        private async void AddFriend_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not SearchResultItem item)
                return;

            try
            {
                await FriendRepository.SendFriendRequestAsync(_myId, item.UserId);
                TryNotifyFriendsChanged(item.UserId);
                await RefreshFriendsAndRequestsAsync();
                await SearchUsersAsync(); // aktualizuj stav tlačidiel vo výsledkoch
            }
            catch (Exception)
            {
                ShowSearchStatus("Žiadosť sa nepodarilo odoslať – skontroluj, či beží MySQL.");
            }
        }

        private async void AcceptRequest_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not RequestItem request)
                return;

            try
            {
                await FriendRepository.AcceptRequestAsync(request.FriendshipId, _myId);
                TryNotifyFriendsChanged(request.OtherUserId);
                await RefreshFriendsAndRequestsAsync();
            }
            catch (Exception)
            {
                MessageBox.Show("Žiadosť sa nepodarilo prijať – skontroluj, či beží MySQL.", "ChatApp");
            }
        }

        private async void DeclineRequest_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not RequestItem request)
                return;

            try
            {
                await FriendRepository.DeclineRequestAsync(request.FriendshipId, _myId);
                TryNotifyFriendsChanged(request.OtherUserId);
                await RefreshFriendsAndRequestsAsync();
            }
            catch (Exception)
            {
                MessageBox.Show("Žiadosť sa nepodarilo zrušiť – skontroluj, či beží MySQL.", "ChatApp");
            }
        }

        private async void TryNotifyFriendsChanged(int userId)
        {
            try { await _client.NotifyFriendsChangedAsync(userId); }
            catch { /* server nebeží – protistrana si dáta načíta pri ďalšom pripojení */ }
        }

        // ===== Konverzácia =====

        private async void FriendsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (FriendsList.SelectedItem is not FriendItem item)
                return;

            if (_selectedFriend?.UserId == item.UserId)
            {
                _selectedFriend = item; // len obnovený zoznam, konverzáciu netreba načítavať
                ApplyResponsiveLayout();
                return;
            }

            _selectedFriend = item;
            item.HasUnread = false;
            _typingHideTimer.Stop();
            _typingUserId = null;
            _lastTypingSentUtc = DateTime.MinValue;
            ApplyResponsiveLayout();
            await LoadConversationAsync(item);
        }

        private async Task LoadConversationAsync(FriendItem friend)
        {
            EmptyStatePanel.Visibility = Visibility.Collapsed;
            ConversationPanel.Visibility = Visibility.Visible;
            ConvFriendEmail.Text = friend.Email;
            UpdateConversationHeader();
            HideInputHint();

            _messages.Clear();
            try
            {
                var history = await MessageRepository.GetConversationAsync(_myId, friend.UserId);
                if (_selectedFriend?.UserId != friend.UserId)
                    return; // používateľ medzitým prepol na iného priateľa

                foreach (var message in history)
                    _messages.Add(MessageItem.From(message, _myId));
                ScrollMessagesToEnd();
            }
            catch (Exception)
            {
                ShowInputHint("Nepodarilo sa načítať históriu – skontroluj, či beží MySQL.");
            }

            MessageInput.Focus();
        }

        private void CloseConversation()
        {
            _selectedFriend = null;
            FriendsList.SelectedItem = null;
            _messages.Clear();
            ConversationPanel.Visibility = Visibility.Collapsed;
            EmptyStatePanel.Visibility = Visibility.Visible;
            ApplyResponsiveLayout();
        }

        private void UpdateConversationHeader()
        {
            if (_selectedFriend is null)
                return;

            bool online = _selectedFriend.IsOnline;
            ConvStatusDot.Fill = online ? OnlineBrush : OfflineBrush;
            ConvFriendStatus.Text = _typingUserId == _selectedFriend.UserId && _typingHideTimer.IsEnabled
                ? "píše…"
                : online ? "online" : "offline";
        }

        private void HideTypingIndicator()
        {
            _typingHideTimer.Stop();
            _typingUserId = null;
            UpdateConversationHeader();
        }

        // ===== Odosielanie správ =====

        private async void SendButton_Click(object sender, RoutedEventArgs e) => await SendCurrentMessageAsync();

        private async void GifButton_Click(object sender, RoutedEventArgs e) => await SendGifAsync();

        private async void FileButton_Click(object sender, RoutedEventArgs e) => await SendFileAsync();

        private async void MessageInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await SendCurrentMessageAsync();
            }
        }

        private async void MessageInput_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_selectedFriend is null || MessageInput.Text.Length == 0)
                return;

            var now = DateTime.UtcNow;
            if (now - _lastTypingSentUtc < TypingSendThrottle)
                return;

            _lastTypingSentUtc = now;
            try { await _client.SendTypingAsync(_selectedFriend.UserId); }
            catch { /* typing indikátor je doplnková informácia; chybu netreba ukazovať používateľovi */ }
        }

        private async Task SendCurrentMessageAsync()
        {
            if (_selectedFriend is null)
                return;

            string text = MessageInput.Text.Trim();
            if (text.Length == 0)
                return;

            HideInputHint();
            try
            {
                // správa sa zobrazí, až keď ju server potvrdí (echo cez WebSocket)
                await _client.SendChatMessageAsync(_selectedFriend.UserId, text);
                MessageInput.Clear();
                MessageInput.Focus();
            }
            catch (InvalidOperationException)
            {
                ShowInputHint("Server nie je dostupný, správa sa neodoslala.");
            }
            catch (Exception)
            {
                ShowInputHint("Správu sa nepodarilo odoslať.");
            }
        }

        private async Task SendGifAsync()
        {
            var friend = _selectedFriend;
            if (friend is null)
                return;

            var dialog = new OpenFileDialog
            {
                Title = "Vyber GIF",
                Filter = "GIF súbory (*.gif)|*.gif",
                CheckFileExists = true,
                Multiselect = false,
            };

            if (dialog.ShowDialog() != true)
                return;

            var file = new FileInfo(dialog.FileName);
            if (!file.Exists)
                return;

            if (file.Length == 0 || file.Length > MaxGifBytes)
            {
                ShowInputHint("GIF môže mať najviac 3 MB.");
                return;
            }

            byte[] bytes;
            try
            {
                bytes = await File.ReadAllBytesAsync(file.FullName);
            }
            catch
            {
                ShowInputHint("GIF sa nepodarilo načítať.");
                return;
            }

            if (!LooksLikeGif(bytes))
            {
                ShowInputHint("Vybraný súbor nie je platný GIF.");
                return;
            }

            HideInputHint();
            try
            {
                await _client.SendGifAsync(friend.UserId, bytes);
                MessageInput.Focus();
            }
            catch (InvalidOperationException)
            {
                ShowInputHint("Server nie je dostupný, GIF sa neodoslal.");
            }
            catch (Exception)
            {
                ShowInputHint("GIF sa nepodarilo odoslať.");
            }
        }

        private async Task SendFileAsync()
        {
            var friend = _selectedFriend;
            if (friend is null)
                return;

            var dialog = new OpenFileDialog
            {
                Title = "Vyber súbor",
                Filter = "Všetky súbory (*.*)|*.*",
                CheckFileExists = true,
                Multiselect = false,
            };

            if (dialog.ShowDialog() != true)
                return;

            var file = new FileInfo(dialog.FileName);
            if (!file.Exists)
                return;

            if (file.Length == 0 || file.Length > MaxFileBytes)
            {
                ShowInputHint("Súbor môže mať najviac 5 MB.");
                return;
            }

            byte[] bytes;
            try
            {
                bytes = await File.ReadAllBytesAsync(file.FullName);
            }
            catch
            {
                ShowInputHint("Súbor sa nepodarilo načítať.");
                return;
            }

            HideInputHint();
            try
            {
                await _client.SendFileAsync(friend.UserId, Path.GetFileName(file.FullName), bytes);
                MessageInput.Focus();
            }
            catch (InvalidOperationException)
            {
                ShowInputHint("Server nie je dostupný, súbor sa neodoslal.");
            }
            catch (Exception)
            {
                ShowInputHint("Súbor sa nepodarilo odoslať.");
            }
        }

        private static bool LooksLikeGif(byte[] bytes)
            => bytes.Length >= 6
               && bytes[0] == 'G'
               && bytes[1] == 'I'
               && bytes[2] == 'F'
               && bytes[3] == '8'
               && (bytes[4] == '7' || bytes[4] == '9')
               && bytes[5] == 'a';

        private void SaveFile_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not MessageItem item || item.FileBytes is null)
                return;

            var dialog = new SaveFileDialog
            {
                Title = "Uložiť súbor",
                FileName = string.IsNullOrWhiteSpace(item.FileName) ? "subor" : item.FileName,
                Filter = "Všetky súbory (*.*)|*.*",
            };

            if (dialog.ShowDialog() != true)
                return;

            try
            {
                File.WriteAllBytes(dialog.FileName, item.FileBytes);
                HideInputHint();
            }
            catch
            {
                ShowInputHint("Súbor sa nepodarilo uložiť.");
            }
        }

        private void ScrollMessagesToEnd()
            => Dispatcher.BeginInvoke(() => MessagesScroll.ScrollToEnd(), DispatcherPriority.Background);

        private void ShowInputHint(string message)
        {
            InputHintText.Text = message;
            InputHintText.Visibility = Visibility.Visible;
        }

        private void HideInputHint() => InputHintText.Visibility = Visibility.Collapsed;

        // ===== Smajlíky =====

        private void BuildEmojiPicker()
        {
            var style = (Style)FindResource("EmojiPickButton");
            foreach (string emoji in Emojis)
            {
                var button = new Button
                {
                    Content = new EmojiTextBlock { Text = emoji, FontSize = 17 },
                    Style = style,
                    ToolTip = emoji,
                };
                button.Click += (_, _) => InsertEmoji(emoji);
                EmojiPanel.Children.Add(button);
            }
        }

        private void EmojiButton_Click(object sender, RoutedEventArgs e)
            => EmojiPopup.IsOpen = !EmojiPopup.IsOpen;

        private void InsertEmoji(string emoji)
        {
            int caret = MessageInput.CaretIndex;
            MessageInput.Text = MessageInput.Text.Insert(caret, emoji);
            MessageInput.CaretIndex = caret + emoji.Length;
            MessageInput.Focus();
        }
    }
}
