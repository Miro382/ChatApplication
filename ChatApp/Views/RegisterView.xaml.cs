using ChatApp.Source;
using System.Windows;
using System.Windows.Controls;

namespace ChatApp.Views
{
    /// <summary>
    /// Registrácia nového používateľa (email + heslo).
    /// </summary>
    public partial class RegisterView : UserControl
    {
        public RegisterView()
        {
            InitializeComponent();
        }

        private MainWindow Main => (MainWindow)Window.GetWindow(this)!;

        private void View_Loaded(object sender, RoutedEventArgs e) => EmailBox.Focus();

        private void Back_Click(object sender, RoutedEventArgs e) => Main.ShowWelcome();

        private void GoToLogin_Click(object sender, RoutedEventArgs e) => Main.ShowLogin();

        private async void Register_Click(object sender, RoutedEventArgs e)
        {
            HideError();

            string email = EmailBox.Text.Trim();
            string password = PasswordInput.Password;
            string passwordConfirm = PasswordConfirmInput.Password;

            if (string.IsNullOrEmpty(email) || string.IsNullOrEmpty(password) || string.IsNullOrEmpty(passwordConfirm))
            {
                ShowError("Vyplň všetky polia.");
                return;
            }

            if (!InputValidator.IsValidEmail(email))
            {
                ShowError("Zadaj platnú emailovú adresu.");
                return;
            }

            if (password.Length < InputValidator.MinPasswordLength)
            {
                ShowError($"Heslo musí mať aspoň {InputValidator.MinPasswordLength} znakov.");
                return;
            }

            if (password != passwordConfirm)
            {
                ShowError("Heslá sa nezhodujú.");
                return;
            }

            SetBusy(true);
            try
            {
                User user = await UserRepository.RegisterAsync(email, password);
                Main.ShowLogin("Účet bol vytvorený. Teraz sa môžeš prihlásiť.", user.Email);
            }
            catch (EmailAlreadyRegisteredException ex)
            {
                ShowError(ex.Message);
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

        private void HideError() => ErrorText.Visibility = Visibility.Collapsed;

        private void ShowError(string message)
        {
            ErrorText.Text = message;
            ErrorText.Visibility = Visibility.Visible;
        }

        private void SetBusy(bool busy)
        {
            RegisterButton.IsEnabled = !busy;
            EmailBox.IsEnabled = !busy;
            PasswordInput.IsEnabled = !busy;
            PasswordConfirmInput.IsEnabled = !busy;
            RegisterButton.Content = busy ? "Vytváram účet…" : "Vytvoriť účet";
        }
    }
}
