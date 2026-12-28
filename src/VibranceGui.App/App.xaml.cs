using System.IO;
using System.Windows;
using System.Windows.Threading;
using VibranceGui.Ipc;

namespace VibranceGui.App;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;
        if (e.Args is ["--card"])
        {
            // The agent does this when the mouse gets to the tray icon, so most of the work is done before the click.
            var card = new CardWindow();
            MainWindow = card;
            card.Prepare();
            return;
        }

        var window = new MainWindow();
        MainWindow = window;
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        // Normally the agent already runs and answers at once. Only a slow start gets a window without content.
        var slow = new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Normal, (_, _) => window.Show(), Dispatcher);
        bool stay = await window.ConnectAsync();
        slow.Stop();
        if (!stay) Shutdown();
        else if (!closed) window.Show();
        if (!stay || closed) return;
        Updates.RemoveLeftovers(AppContext.BaseDirectory);
        await window.LookForUpdateAsync();
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "vibranceGUI");
        try
        {
            Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, "window.log"), $"{DateTime.Now:s} {e.Exception}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The message below still says what happened.
        }
        MessageBox.Show($"The window has to close: {e.Exception.Message}\n\nYour games keep their levels. Details are in {folder}\\window.log.", "vibranceGUI", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
        Current.Shutdown(1);
    }
}
