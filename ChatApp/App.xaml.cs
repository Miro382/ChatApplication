using ChatApp.Source;
using System.Windows;

namespace ChatApp
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // server sa štartuje hneď pri spustení appky, nech je pripravený skôr,
            // ako sa používateľ prihlási (ChatView to pre istotu zopakuje)
            _ = ServerLauncher.EnsureServerRunningAsync();
        }
    }
}
