using System.Windows;
using System.Windows.Controls;

namespace ChatApp.Views
{
    /// <summary>
    /// Úvodné menu pre neprihláseného používateľa.
    /// </summary>
    public partial class WelcomeView : UserControl
    {
        public WelcomeView()
        {
            InitializeComponent();
        }

        private MainWindow Main => (MainWindow)Window.GetWindow(this)!;

        private void GoToLogin_Click(object sender, RoutedEventArgs e) => Main.ShowLogin();

        private void GoToRegister_Click(object sender, RoutedEventArgs e) => Main.ShowRegister();
    }
}
