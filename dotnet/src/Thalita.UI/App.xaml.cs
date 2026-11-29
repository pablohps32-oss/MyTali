using System.Windows;
using System.IO;
using Thalita.Core;

namespace Thalita.UI;

public partial class App : Application
{
    public App()
    {
        try
        {
            NativeDllSearchPolicy.ApplyOrThrow();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"O My Tali não conseguiu aplicar a política segura de carregamento de bibliotecas do Windows. O aplicativo será encerrado.\n\n{ex.Message}",
                "My Tali — inicialização segura",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(-1);
            return;
        }

        DispatcherUnhandledException += (_, e) =>
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProjectThalita", "logs");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "application-errors.log"), $"[{DateTimeOffset.Now:O}] {e.Exception}\r\n\r\n");
            }
            catch { }
            MessageBox.Show("My Tali encontrou um erro e registrou os detalhes na pasta de dados local ProjectThalita\\logs.", $"My Tali {Thalita.UI.MainWindow.GetShortProductVersion()}", MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        };
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ThemeService.StopWatching();
        base.OnExit(e);
    }
}
