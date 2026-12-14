using System.Windows;
using System.Windows.Threading;

namespace OrganizadorArchivos;

public partial class App : Application
{
    void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppDialog.Show(L.T("An unexpected error occurred:\n\n", "Ocurrió un error inesperado:\n\n") + e.Exception.Message,
            "Archivum", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
