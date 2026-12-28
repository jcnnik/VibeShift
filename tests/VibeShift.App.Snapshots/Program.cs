using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VibeShift.App;
using VibeShift.Ipc;
using VibeShift.Windows;

namespace VibeShift.App.Snapshots;

internal static class Program
{
    private static readonly RunningProgram[] Running =
    [
        new("firefox.exe", null, "Firefox"), new("VALORANT-Win64-Shipping.exe", null, "VALORANT"), new("Discord.exe", null, "Discord"),
        new("Palworld.exe", null, "Palworld"), new("notepad.exe", Path.Combine(Environment.SystemDirectory, "notepad.exe"), "Notepad"),
    ];

    private static readonly BindingListener Bindings = new();
    private static string _folder = "";
    private static StartMenu s_startMenu = null!;

    [STAThread]
    private static int Main(string[] args)
    {
        _folder = Path.GetFullPath(args.Length > 0 ? args[0] : "snapshots");
        Directory.CreateDirectory(_folder);
        s_startMenu = new StartMenu(Directory.CreateTempSubdirectory("vibeshift-test-").FullName, Environment.ProcessPath!);
        PresentationTraceSources.Refresh();
        foreach (var source in new[] { PresentationTraceSources.DataBindingSource, PresentationTraceSources.ResourceDictionarySource })
        {
            source.Switch.Level = SourceLevels.Warning; // Off unless a debugger is attached.
            source.Listeners.Add(Bindings);
        }

        // Not the App class of the window: that one would connect to an agent.
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        foreach (string part in new[] { "Colours", "Styles" })
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"/VibeShift;component/Look/{part}.xaml", UriKind.Relative) });
        try
        {
            // "window" or "card" as the second argument runs one half, so that both can run at the same time.
            if (args is not [_, "card"]) Window();
            if (args is not [_, "window"]) Card();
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

    private static void Window()
    {
        var agent = new FakeAgent(FakeAgent.Example(4));
        var window = Open(agent);
        Expect(window.GameName.Text == "VALORANT" && window.GameNote.Text == "Running now", $"{window.GameName.Text} {window.GameNote.Text}");
        Expect(window.Tiles.Children.OfType<Button>().Take(2).Select(t => ((TextBlock)((Grid)((StackPanel)((Border)t.Content).Child).Children[0]).Children[1]).Text).SequenceEqual(["0", "70"]), "0 is the normal picture");
        Save(window, "window");

        window.Scale.RaiseMovedForTest(92);
        Settle();
        Expect(agent.State.Profiles[0].Level == 92, "the slider did not reach the agent");

        Click((Button)window.Tiles.Children[4]);
        Expect(window.GameName.Text == "GTA V", "select a tile");
        Save(window, "other-game");
        Click(window.MenuButton);
        Save(window, "menu");
        window.OnlyGameDisplay.IsChecked = false;
        Click(window.OnlyGameDisplay);
        Expect(!agent.State.Profiles[3].OnlyGameDisplay, "all displays");
        Click(window.TryButton);
        Expect(agent.Calls[^1] == "preview 65" && window.GameNote.Text == "On your display now", "try it");

        Click(window.PauseButton);
        Expect(agent.State.Paused, "pause");
        Save(window, "paused");
        Click(window.PauseButton);

        Click((Button)window.Tiles.Children[0]);
        Save(window, "desktop");
        Click(window.MenuButton);
        window.KeepDesktop.IsChecked = true;
        Click(window.KeepDesktop);
        Expect(agent.State.DesktopLevel is null && window.Unchanged.IsVisible, "leave the desktop alone");
        Expect(window.MenuLayer.IsVisible, "the menu stays open while its switches are used");
        window.MenuLayer.Visibility = Visibility.Collapsed;
        Save(window, "desktop-unchanged");
        window.Scale.RaiseMovedForTest(55);
        Settle();
        Expect(agent.State.DesktopLevel == 55, "moving the slider takes the desktop over again");
        window.Close();

        window = Open(agent = new FakeAgent(FakeAgent.Example(4)));
        window.OpenSheet(window.AddSheet);
        Save(window, "add");
        window.SearchBox.Text = "pal";
        Settle();
        Expect(window.RunningList.Children.Count == 1, "search");
        window.SearchBox.Text = "nothing like this";
        Save(window, "add-nothing");
        window.OpenSheet(window.SettingsSheet);
        Expect(window.DisplayList.Children[0] is StackPanel { Children: [TextBlock { Text: "MAG 272QP X24" }, ..] }, "the main display comes first");
        Flip(window.StartMenuSwitch);
        Expect(s_startMenu.HasEntry && agent.Calls.Count == 0, "the Start menu has nothing to do with autostart");
        Flip(window.AutostartSwitch);
        Expect(!agent.State.Autostart && s_startMenu.HasEntry, "autostart has nothing to do with the Start menu");
        Flip(window.AutostartSwitch);
        Save(window, "settings");
        Flip(window.StartMenuSwitch);
        Expect(!s_startMenu.HasEntry && window.StartMenuSwitch.IsChecked == false, "remove it from the Start menu");
        window.Close();

        window = Open(agent = new FakeAgent(FakeAgent.Example(10)));
        Save(window, "eleven-tiles");
        Click((Button)window.Tiles.Children[3]);
        Click(window.RemoveButton);
        Expect(agent.State.Profiles.Length == 9 && window.MessageText.Text.StartsWith("Counter-Strike 2"), "remove");
        Save(window, "removed");
        Click(window.MessageAction);
        Expect(agent.State.Profiles.Length == 10 && agent.State.Profiles[2].Name == "Counter-Strike 2" && window.GameName.Text == "Counter-Strike 2", "undo");
        window.Close();

        window = Open(agent = new FakeAgent(FakeAgent.Example(4) with { Autostart = false, AnotherAutostart = true, Notice = "Something else" }));
        Expect(window.MessageAction.IsVisible, "offer to start this one with Windows");
        Save(window, "another-autostart");
        Click(window.MessageAction);
        Expect(agent.State.Autostart && window.MessageText.Text == "Something else" && !window.MessageAction.IsVisible, "take over the autostart");
        window.ShowUpdate(new Update("3.1.0", "", ""));
        Expect(window.MessageText.Text == "Version 3.1.0 is available." && window.MessageAction.IsVisible, "offer the update");
        Save(window, "update");
        window.Close();

        bool switched = false;
        window = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
        window.ShowProblem("The old vibranceGUI is running", "Only one of the two can run at a time. Switching closes vibranceGUI and takes over its start with Windows.", "Switch to VibeShift", () => switched = true);
        window.Show();
        Save(window, "original-running");
        Click(window.ProblemAction);
        Expect(switched && !window.ProblemPanel.IsVisible, "the button of a problem");
        window.Close();

        window = Open(agent = new FakeAgent(FakeAgent.Example(0) with { DesktopLevel = null, Autostart = false }));
        Save(window, "first-start");
        Flip(window.FirstAutostart);
        Expect(agent.State.Autostart && !s_startMenu.HasEntry, "autostart at the first start");
        Flip(window.FirstStartMenu);
        Expect(s_startMenu.HasEntry && window.FirstAutostart.IsChecked == true, "Start menu at the first start");
        s_startMenu.Set(false);
        window.OpenSheet(window.SettingsSheet);
        Expect(window.StartMenuSwitch.IsChecked == false, "notice an entry that was deleted by hand");
        s_startMenu.Set(true);
        window.OpenSheet(window.SettingsSheet);
        Settle();
        Expect(window.AutostartSwitch.IsChecked == true && window.StartMenuSwitch.IsChecked == true, "the settings show the same");
        window.Close();
    }

    private static void Card()
    {
        var agent = new FakeAgent(FakeAgent.Example(4));
        var card = new CardWindow { ListRunning = () => Running };
        card.Attach(agent, agent.State);
        card.KeepOpenForTest = true;
        card.OpenAt(1, 1);
        Save(card, "card");
        object icon = card.Badge.Content;
        card.Scale.RaiseMovedForTest(70);
        Settle();
        Expect(agent.State.Profiles[0].Level == 70, "the slider of the card did not reach the agent");
        Expect(ReferenceEquals(icon, card.Badge.Content), "the slider must not replace the icon, which would flicker");
        bool scrollBar = false;
        card.ListArea.LayoutUpdated += (_, _) => scrollBar |= card.ListArea.ComputedVerticalScrollBarVisibility == Visibility.Visible;
        foreach (bool open in new[] { true, false, true })
        {
            card.ListButton.IsChecked = open;
            Click(card.ListButton);
            Expect(card.ListArea.ActualHeight > 0 == open, "open and close the list");
        }
        Expect(!scrollBar, "a short list must not show a scroll bar, not even while it moves");
        Click((Button)card.Games.Children[2]);
        Expect(card.GameName.Text == "Marvel Rivals", "select in the card");
        Save(card, "card-list");
        Click(card.PauseButton);
        Expect(agent.State.Paused, "pause in the card");
        card.ShowUpdate(new Update("3.1.0", "", ""));
        Save(card, "card-paused");
        card.HideCard();
        Settle();
        Expect(!card.IsVisible, "hide the card");
        card.Attach(agent, agent.State);
        card.OpenAt(1, 1);
        Settle();
        Expect(card.IsVisible && card.Root.IsVisible && card.ListArea.ActualHeight == 0 && card.ListButton.IsChecked == false, "the card comes back with a closed list");
        card.Close();
    }

    private static MainWindow Open(FakeAgent agent)
    {
        var window = new MainWindow { ListRunning = () => Running, StartMenu = s_startMenu, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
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

    /// <summary>What a click does with a switch.</summary>
    private static void Flip(CheckBox box)
    {
        box.IsChecked = box.IsChecked != true;
        Click(box);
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

    private static void Save(Window window, string name)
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
