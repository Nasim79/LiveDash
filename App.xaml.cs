using System;
using System.Windows;

namespace LiveDash
{
    public partial class App : System.Windows.Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            ShutdownMode = ShutdownMode.OnExplicitShutdown;

            try
            {
                var window = new MainWindow();
                MainWindow = window;
                window.Show();
                window.Activate();
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show(
                    $"Failed to initialize MainWindow:\n{ex.Message}",
                    "LiveDash Startup Error");
                Shutdown();
            }
        }
    }
}
