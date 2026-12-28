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
        WindowSettings.Load();
        if (e.Args is ["--card", var x, var y] && int.TryParse(x, out int left) && int.TryParse(y, out int top))
        {
            await OpenCardAsync(new CardWindow(left, top));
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
    }

    /// <summary>The agent starts this program with "--card" and the place of the click on the tray icon.</summary>
    private async Task OpenCardAsync(CardWindow card)
    {
        MainWindow = card;
        if (await card.ConnectAsync())
        {
            card.Show();
            return;
        }
        CardWindow.StartWindow(); // It has the room to explain what is wrong.
        Shutdown();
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
