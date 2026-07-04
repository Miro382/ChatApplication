using System.Diagnostics;
using System.IO;
using System.Net.Sockets;

namespace ChatApp.Source
{
    /// <summary>
    /// Ak lokálny ChatApp.Server nebeží, pokúsi sa ho nájsť a spustiť,
    /// aby na demo stačilo spustiť samotnú WPF aplikáciu.
    /// </summary>
    public static class ServerLauncher
    {
        private const int ServerPort = 5210;
        private static DateTime _lastAttempt = DateTime.MinValue;

        public static async Task EnsureServerRunningAsync()
        {
            if (await IsPortOpenAsync())
                return;

            // max jeden pokus o spustenie za 10 sekúnd (server chvíľu štartuje)
            if (DateTime.Now - _lastAttempt < TimeSpan.FromSeconds(10))
                return;
            _lastAttempt = DateTime.Now;

            string? exePath = FindServerExecutable();
            if (exePath is null)
                return;

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = exePath,
                    WorkingDirectory = Path.GetDirectoryName(exePath)!,
                    UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Minimized,
                });
            }
            catch
            {
                // nepodarilo sa spustiť – klient to ďalej skúša cez reconnect a stav vidno v UI
            }
        }

        private static async Task<bool> IsPortOpenAsync()
        {
            try
            {
                using var client = new TcpClient();
                var connectTask = client.ConnectAsync("localhost", ServerPort);
                var finished = await Task.WhenAny(connectTask, Task.Delay(400));
                return finished == connectTask && client.Connected;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Hľadá ChatApp.Server.exe vedľa aplikácie (publish) alebo vo vývojovej štruktúre
        /// solution – smerom nahor od adresára aplikácie aj od pracovného adresára.
        /// </summary>
        private static string? FindServerExecutable()
        {
            foreach (string root in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
            {
                var directory = new DirectoryInfo(root);
                for (int level = 0; level < 8 && directory is not null; level++, directory = directory.Parent)
                {
                    string[] candidates =
                    {
                        Path.Combine(directory.FullName, "ChatApp.Server.exe"),
                        Path.Combine(directory.FullName, "ChatApp.Server", "bin", "Debug", "net10.0", "ChatApp.Server.exe"),
                        Path.Combine(directory.FullName, "ChatApp.Server", "bin", "Release", "net10.0", "ChatApp.Server.exe"),
                    };

                    foreach (string candidate in candidates)
                    {
                        if (IsRunnableServer(candidate))
                            return candidate;
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// Exe samotné nestačí – apphost potrebuje vedľa seba aj dll a runtimeconfig
        /// (chráni pred neúplnými kópiami výstupu buildu).
        /// </summary>
        private static bool IsRunnableServer(string exePath)
        {
            string directory = Path.GetDirectoryName(exePath)!;
            return File.Exists(exePath)
                && File.Exists(Path.Combine(directory, "ChatApp.Server.dll"))
                && File.Exists(Path.Combine(directory, "ChatApp.Server.runtimeconfig.json"));
        }
    }
}
