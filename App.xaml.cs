using System.Windows;

namespace AppInternetBlocker;

public partial class App : Application
{
    public App()
    {
        DispatcherUnhandledException += (_, e) =>
        {
            MessageBox.Show(e.Exception.ToString(), "Startup / Runtime Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
            Shutdown(1);
        };

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
            {
                MessageBox.Show(ex.ToString(), "Fatal Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        };
    }
}