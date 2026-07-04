using ChatApp.Source;
using ChatApp.Views;
using System.Windows;

namespace ChatApp
{
    /// <summary>
    /// Hlavné okno – drží aktuálnu obrazovku a prepína medzi nimi.
    /// </summary>
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();

            if (Session.IsLoggedIn)
                ShowChat();
            else
                ShowWelcome();
        }

        public void ShowWelcome() => RootContent.Content = new WelcomeView();

        public void ShowLogin(string? infoMessage = null, string? prefillEmail = null)
            => RootContent.Content = new LoginView(infoMessage, prefillEmail);

        public void ShowRegister() => RootContent.Content = new RegisterView();

        public void ShowChat() => RootContent.Content = new ChatView();
    }
}
