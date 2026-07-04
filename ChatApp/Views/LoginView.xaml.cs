using ChatApp.Source;
using System.Windows;
using System.Windows.Controls;

namespace ChatApp.Views
{
    /// <summary>
    /// Prihlásenie existujúceho používateľa.
    /// </summary>
    public partial class LoginView : UserControl
    {
        public LoginView()
        {
            InitializeComponent();
        }

        public LoginView(string? infoMessage, string? prefillEmail) : this()
        {
            if (!string.IsNullOrEmpty(infoMessage))
            {
                InfoText.Text = infoMessage;
                InfoText.Visibility = Visibility.Visible;
            }

            if (!string.IsNullOrEmpty(prefillEmail))
                EmailBox.Text = prefillEmail;
        }

        private MainWindow Main => (MainWindow)Window.GetWindow(this)!;

        private void View_Loaded(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(EmailBox.Text))
                EmailBox.Focus();
            else
                PasswordInput.Focus();
        }

        private void Back_Click(object sender, RoutedEventArgs e) => Main.ShowWelcome();

        private void GoToRegister_Click(object sender, RoutedEventArgs e) => Main.ShowRegister();

        private async void Login_Click(object sender, RoutedEventArgs e)
        {
            HideMessages();

            string email = EmailBox.Text.Trim();
            string password = PasswordInput.Password;

            if (string.IsNullOrEmpty(email) || string.IsNullOrEmpty(password))
            {
                ShowError("Vyplň email aj heslo.");
                return;
            }

            if (!InputValidator.IsValidEmail(email))
            {
                ShowError("Zadaj platnú emailovú adresu.");
                return;
            }

            SetBusy(true);
            try
            {
                User? user = await UserRepository.LoginAsync(email, password);
                if (user is null)
                {
                    ShowError("Nesprávny email alebo heslo.");
                    return;
                }

                Session.SignIn(user);
                Main.ShowChat();
            }
            catch (Exception ex)
            {
                ShowError($"Nepodarilo sa pripojiť k databáze. Skontroluj, či beží MySQL server.\n({ex.Message})");
            }
            finally
            {
                SetBusy(false);
            }
        }

        private void HideMessages()
        {
            ErrorText.Visibility = Visibility.Collapsed;
            InfoText.Visibility = Visibility.Collapsed;
        }

        private void ShowError(string message)
        {
            ErrorText.Text = message;
            ErrorText.Visibility = Visibility.Visible;
        }

        private void SetBusy(bool busy)
        {
            LoginButton.IsEnabled = !busy;
            EmailBox.IsEnabled = !busy;
            PasswordInput.IsEnabled = !busy;
            LoginButton.Content = busy ? "Prihlasujem…" : "Prihlásiť sa";
        }
    }
}
