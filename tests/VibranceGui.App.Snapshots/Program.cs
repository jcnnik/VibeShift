using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VibranceGui.App;
using VibranceGui.Ipc;
using VibranceGui.Windows;

namespace VibranceGui.App.Snapshots;

internal static class Program
{
    private static readonly RunningProgram[] Running =
    [
        new("firefox.exe", null, "Firefox"), new("Overwatch.exe", null, "Overwatch"), new("Discord.exe", null, "Discord"), new("Palworld.exe", null, "Palworld"),
    ];

    private static readonly BindingListener Bindings = new();
    private static string _folder = "";

    [STAThread]
    private static int Main(string[] args)
    {
        _folder = Path.GetFullPath(args.Length > 0 ? args[0] : "snapshots");
        Directory.CreateDirectory(_folder);
        PresentationTraceSources.Refresh();
        foreach (var source in new[] { PresentationTraceSources.DataBindingSource, PresentationTraceSources.ResourceDictionarySource })
        {
            source.Switch.Level = SourceLevels.Warning; // Off unless a debugger is attached.
            source.Listeners.Add(Bindings);
        }

        // Not the App class of the window: that one would connect to an agent.
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        foreach (string part in new[] { "Light", "Styles" })
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"/vibranceGUI;component/Look/{part}.xaml", UriKind.Relative) });
        try
        {
            foreach (var look in new[] { LookChoice.Light, LookChoice.Dark })
            {
                Look.Preview(look);
                Pass(look.ToString().ToLowerInvariant());
            }
            if (Bindings.Lines.Count > 0) throw new InvalidOperationException("WPF reported:\n" + string.Join("\n", Bindings.Lines));
            Console.WriteLine($"Pictures are in {_folder}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static void Pass(string look)
    {
        var agent = new FakeAgent(FakeAgent.Example(4));
        var window = Open(agent);
        Save(window, $"{look}-main");

        window.Scale.RaiseMovedForTest(92);
        Settle();
        Expect(agent.State.Profiles[0].Level == 92, "the slider did not reach the agent");
        Expect(window.LevelText.Text == "92", $"the number shows {window.LevelText.Text}");

        Click(window.PauseButton);
        Expect(agent.State.Paused && window.PauseButton.Content is "Resume", "pause");
        Save(window, $"{look}-paused");
        Click(window.PauseButton);

        Click((Button)window.Tabs.Children[0]);
        Save(window, $"{look}-desktop");
        window.KeepDesktop.IsChecked = true;
        Click(window.KeepDesktop);
        Expect(agent.State.DesktopLevel is null && !window.Scale.IsEnabled, "leave the desktop alone");
        Save(window, $"{look}-desktop-unchanged");

        window.OpenSheet(window.AddSheet);
        Save(window, $"{look}-add");
        window.SearchBox.Text = "pal";
        Settle();
        Expect(window.RunningList.Children.Count == 1, "search");
        window.SearchBox.Text = "nothing like this";
        Save(window, $"{look}-add-nothing");
        window.OpenSheet(window.SettingsSheet);
        Save(window, $"{look}-settings");
        window.Close();

        agent = new FakeAgent(FakeAgent.Example(10));
        window = Open(agent);
        window.OpenSheet(window.GamesSheet);
        Save(window, $"{look}-games");
        window.RemoveForTest("3");
        Settle();
        Expect(agent.State.Profiles.Length == 9 && window.MessageText.Text.StartsWith("Counter-Strike 2"), "remove");
        Save(window, $"{look}-removed");
        Click(window.MessageAction);
        Expect(agent.State.Profiles.Length == 10 && agent.State.Profiles[2].Name == "Counter-Strike 2", "undo");
        window.Close();

        agent = new FakeAgent(FakeAgent.Example(0) with { DesktopLevel = null, Notice = "The settings of the original vibranceGUI were imported." });
        window = Open(agent);
        Save(window, $"{look}-first");
        window.Close();
    }

    private static MainWindow Open(FakeAgent agent)
    {
        var window = new MainWindow { ListRunning = () => Running, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
        window.Attach(agent, agent.State);
        window.Show();
        Settle();
        return window;
    }

    private static void Click(System.Windows.Controls.Primitives.ButtonBase button)
    {
        button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Settle();
    }

    /// <summary>Lets layout, animations and timers finish.</summary>
    private static void Settle()
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void Save(MainWindow window, string name)
    {
        Settle();
        var content = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            var area = new Rect(0, 0, content.ActualWidth, content.ActualHeight);
            context.DrawRectangle(window.Background, null, area);
            context.DrawRectangle(new VisualBrush(content), null, area);
        }
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(_folder, name + ".png"));
        encoder.Save(file);
    }

    private static void Expect(bool condition, string what)
    {
        if (!condition) throw new InvalidOperationException($"Not as expected: {what}");
    }

    private sealed class BindingListener : TraceListener
    {
        public List<string> Lines { get; } = [];
        public override void Write(string? message) { }
        public override void WriteLine(string? message) => Lines.Add(message ?? "");
    }
}
