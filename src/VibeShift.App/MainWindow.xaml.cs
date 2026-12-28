using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Navigation;
using System.Windows.Shell;
using System.Windows.Threading;
using VibeShift.Ipc;
using VibeShift.Windows;

namespace VibeShift.App;

/// <summary>
/// Shows the state of the agent and sends it what the user changes. Everything visible is set in <see cref="Refresh"/>,
/// from the last state, so there is one place that decides what the window looks like.
/// </summary>
internal sealed partial class MainWindow : Window
{
    private const int PreviewSeconds = 3;
    private const string OtherStarts = "Windows still starts the old vibranceGUI when you sign in.";

    private readonly Session _session;
    private readonly DispatcherTimer _previewing, _undoing;
    private readonly Dictionary<string, TextBlock> _tileLevels = [];
    private HashSet<string> _runningNames = [];
    private readonly HashSet<string> _dismissed = [];
    private Update? _update;
    private bool _updating, _connecting;
    private Action? _messageAction;

    public MainWindow()
    {
        InitializeComponent();
        _session = new Session(() => Scale.IsDragging) { BeforeLevel = PreviewAgainAsync };
        _session.Changed += Refresh;
        _session.LevelChanged += RefreshLevel;
        _session.ShowRequested += ComeToFront;
        _session.Refused += text => ShowMessage(text);
        _session.Disconnected += OnDisconnected;

        _previewing = new DispatcherTimer { Interval = TimeSpan.FromSeconds(PreviewSeconds) };
        _previewing.Tick += (_, _) => EndPreview();
        _undoing = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _undoing.Tick += (_, _) => HideMessage();
        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        PreviewKeyDown += OnWindowKey;
        Closed += (_, _) => _session.Dispose();
    }

    // ---------------------------------------------------------------- connection

    /// <returns>False if another window is open already and this one is not needed.</returns>
    public async Task<bool> ConnectAsync()
    {
        if (_connecting) return true; // Two at once would take each other for another window.
        _connecting = true;
        AgentClient? client = null;
        try
        {
            Show(ConnectingText, _session.State is null);
            _session.Detach();
            _ = AllowSetForegroundWindow(-1); // The other window is in the background and could only blink.
            client = await AgentClient.ConnectAsync(() =>
            {
                if (OriginalProgram.IsRunning) throw new OriginalIsRunningException();
                PipeAgentLink.StartAgent();
            });
            if (await client.ShowOtherWindowAsync())
            {
                client.Dispose();
                return false;
            }
            Attach(new PipeAgentLink(client), await client.SubscribeAsync());
        }
        catch (OriginalIsRunningException)
        {
            ShowProblem("The old vibranceGUI is running", "Only one of the two can run at a time. Switching closes vibranceGUI and takes over its start with Windows.", "Switch to VibeShift", SwitchOver);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or AgentException or Win32Exception or UnauthorizedAccessException)
        {
            client?.Dispose();
            var (title, text) = ex switch
            {
                UnauthorizedAccessException => ("The background part runs as administrator", "Quit it with a right click on its icon next to the clock, then start it normally."),
                TimeoutException => ("The background part does not start", "It recognizes the games and sets their levels, so nothing works without it."),
                _ => ("No connection to the background part", ex.Message),
            };
            ShowProblem(title, text, "Try again", Reconnect);
        }
        finally
        {
            _connecting = false;
        }
        return true;
    }

    private sealed class OriginalIsRunningException : Exception;

    private async void SwitchOver()
    {
        Show(ConnectingText, _session.State is null);
        if (!await OriginalProgram.CloseAsync())
        {
            ShowProblem("The old vibranceGUI does not close", "Quit it with a right click on its icon next to the clock.", "Try again", Reconnect);
            return;
        }
        if (!await ConnectAsync()) Close();
        else if (_session.State?.AnotherAutostart == true) StartWithWindows();
    }

    private async void StartWithWindows() => await _session.SendAsync(l => l.SetAutostartAsync(true));

    private async void Reconnect()
    {
        if (!await ConnectAsync()) Close();
    }

    internal void Attach(IAgentLink link, AgentState state)
    {
        HideMessage();
        Show(ProblemPanel, false);
        LookForRunning();
        _session.Attach(link, state, FirstChoice(state, _runningNames));
    }

    /// <summary>The game that is played, or one that runs, or the first one.</summary>
    internal static string? FirstChoice(AgentState state, HashSet<string> running) =>
        state.ActiveProfileId ?? (state.Profiles.FirstOrDefault(p => running.Contains(p.ExeName)) ?? state.Profiles.FirstOrDefault())?.Id;

    private void OnDisconnected(bool planned)
    {
        if (_updating) return;
        if (planned) Close();
        else ShowMessage("The background part of VibeShift has stopped.", "Start again", Reconnect);
    }

    // ---------------------------------------------------------------- what is visible

    private void Refresh()
    {
        if (_session.State is not { } state) return;
        ConnectingText.Visibility = Visibility.Collapsed;

        bool empty = state.Profiles.IsEmpty;
        Show(LevelPanel, !empty);
        Show(EmptyPanel, empty);
        Show(PauseButton, !empty);
        Show(SettingsButton, true);
        string pause = state.Paused ? "Resume" : "Pause";
        PauseButton.ToolTip = pause;
        AutomationProperties.SetName(PauseButton, pause);
        Symbols.ShowPause(PauseSymbol, state.Paused);
        if (empty) FillSuggestions();
        else FillTiles(state);

        RefreshLevel();
        RefreshSwitches(state);
        RefreshSheet();
        RefreshStateMessage(state);
    }

    /// <summary>The number, the scale and the picture. Runs on every step of the slider.</summary>
    private void RefreshLevel()
    {
        if (_session.State is not { } state) return;
        var profile = _session.Selected;
        int level = _session.Level;
        bool empty = state.Profiles.IsEmpty, untouched = _session.DesktopUntouched, previewing = _previewing.IsEnabled;
        bool lit = !state.Paused && !untouched;
        double strength = (level - 50) / 50.0;
        var look = GameLook.Of(profile);
        string name = profile?.DisplayName ?? "Desktop";
        Resources["Accent"] = Drawing.Brush(look.Main);

        GameName.Text = name;
        GameNote.Text = previewing ? "On your display now"
            : state.Paused ? "Paused"
            : profile is null ? "When no game is in front"
            : IsRunning(profile) ? "Running now" : "";
        Show(Number, !untouched);
        Show(Unchanged, untouched);
        Number.Show(level, look.Main, strength, lit);
        if (!Scale.IsDragging) Scale.Value = level;
        Scale.Show(look.Main, look.Second, lit);
        AutomationProperties.SetName(Scale, $"Vibrance for {profile?.DisplayName ?? "the desktop"}");
        if (_tileLevels.TryGetValue(profile?.Id ?? "", out var tile)) tile.Text = untouched ? "" : Level.Shown(level).ToString();

        Show(KeepDesktop, profile is null);
        Show(OnlyGameDisplay, profile is not null);
        Show(RemoveButton, profile is not null);
        Show(TryButton, !untouched && CurrentDisplay() is null or { SupportsVibrance: true });
        KeepDesktop.IsChecked = state.DesktopLevel is null;
        OnlyGameDisplay.IsChecked = profile?.OnlyGameDisplay;

        // The display already shows this window with its own level. The picture only adds what is missing.
        int shownAt = CurrentDisplay() is { SupportsVibrance: true } display ? display.Level : state.DesktopLevel ?? Level.Min;
        bool comparing = profile is not null && !state.Paused && !previewing;
        double factor = empty ? 0.25 : comparing ? PictureMath.Relative(level, shownAt) : 1;
        // Follows the slider at once, but everything else comes and goes like a light.
        if (Scale.IsDragging || !IsLoaded) Street.Glide(StreetPicture.RightFactorProperty, factor, 0);
        else Street.Glide(StreetPicture.RightFactorProperty, factor);
        Show(Line, comparing);
        Street.Split = comparing ? Line.Position : null;
        Line.Show("Desktop", name);
        Dim.Glide(OpacityProperty, state.Paused ? 0.42 : empty ? 0.55 : 0);
        Floor.Fill = new RadialGradientBrush(look.Main, Color.FromArgb(0, look.Main.R, look.Main.G, look.Main.B)).Frozen();
        Floor.Glide(OpacityProperty, empty || !lit ? 0 : 0.05 + strength * 0.10);
    }

    private bool IsRunning(Profile profile) => profile.Id == _session.State?.ActiveProfileId || _runningNames.Contains(profile.ExeName);

    /// <summary>While this window is in front, no game has focus. So the list of programs says what is running.</summary>
    private void LookForRunning()
    {
        _running = Running();
        _runningNames = _running.Select(p => p.ExeName).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private void FillTiles(AgentState state)
    {
        string key = $"{_session.SelectedId}|{state.Paused}|{string.Join('|', state.Profiles.Select(p => $"{p.Id}{p.DisplayName}{p.ExePath}{IsRunning(p)}"))}";
        Fill(Tiles, key, () =>
        {
            _tileLevels.Clear();
            Tiles.Children.Add(Tile(null));
            foreach (var profile in state.Profiles) Tiles.Children.Add(Tile(profile));
            // Fades out where it goes on.
            Dock.OpacityMask = state.Profiles.Length < 6 ? null
                : new LinearGradientBrush([new(Colors.Black, 0.9), new(Colors.Transparent, 1)], new Point(0, 0), new Point(1, 0)).Frozen();
            int selected = _session.SelectedId is null ? 0 : 1 + state.Profiles.ToList().FindIndex(p => p.Id == _session.SelectedId);
            Dispatcher.BeginInvoke(() => ScrollTo(selected), DispatcherPriority.Loaded);
        });
        foreach (var profile in state.Profiles) _tileLevels[profile.Id].Text = Level.Shown(profile.Level).ToString();
        _tileLevels[""].Text = state.DesktopLevel is int desktop ? Level.Shown(desktop).ToString() : "";
    }

    private Button Tile(Profile? profile)
    {
        var look = GameLook.Of(profile);
        string name = profile?.DisplayName ?? "Desktop";
        bool selected = profile?.Id == _session.SelectedId, live = profile is not null && IsRunning(profile), lit = _session.State?.Paused != true;

        var level = new TextBlock { FontSize = 25, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        level.SetResourceReference(TextBlock.FontFamilyProperty, "NeonFont");
        _tileLevels[profile?.Id ?? ""] = level;
        var badge = look.Badge(32, live && lit);
        badge.HorizontalAlignment = HorizontalAlignment.Left;
        var top = new Grid { Height = 32 };
        top.Children.Add(badge);
        top.Children.Add(level);
        var content = new StackPanel { Margin = new Thickness(13, 11, 13, 0) };
        content.Children.Add(top);
        content.Children.Add(new TextBlock { Text = name, FontSize = 13, FontWeight = FontWeights.Medium, Margin = new Thickness(0, 9, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });

        var face = new Border { CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), Child = content };
        if (selected)
        {
            var ground = Color.FromRgb(0x11, 0x0e, 0x22);
            var tint = PictureMath.Mix((ground.R, ground.G, ground.B), (look.Main.R, look.Main.G, look.Main.B), 0.2);
            face.Background = Drawing.Slanted(Color.FromRgb(tint.R, tint.G, tint.B), ground);
            face.BorderBrush = Drawing.Brush(look.Main);
        }
        else
        {
            face.SetResourceReference(Border.BackgroundProperty, "Glass");
            face.SetResourceReference(Border.BorderBrushProperty, "Line");
        }

        var button = new Button { Content = face, Width = 134, Margin = new Thickness(0, 0, 10, 0) };
        button.SetResourceReference(StyleProperty, "Tile");
        AutomationProperties.SetName(button, live ? $"{name}, running" : name);
        AutomationProperties.SetItemStatus(button, selected ? "selected" : "");
        button.Click += (_, _) => Select(profile?.Id);
        return button;
    }

    private void ScrollTo(int tile)
    {
        const double width = 144;
        double left = tile * width, right = left + width + 40;
        if (left < Dock.HorizontalOffset) Dock.ScrollToHorizontalOffset(left);
        else if (right > Dock.HorizontalOffset + Dock.ViewportWidth) Dock.ScrollToHorizontalOffset(right - Dock.ViewportWidth);
    }

    private void OnDockWheel(object sender, MouseWheelEventArgs e)
    {
        Dock.ScrollToHorizontalOffset(Dock.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    private void Select(string? profileId)
    {
        EndPreview();
        if (_session.Select(profileId)) Number.FadeIn();
    }

    private void OnLineMoved(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (Street?.Split is not null) Street.Split = Line.Position;
    }

    // ---------------------------------------------------------------- what the user does

    private async void OnLevelMoved(int level) => await _session.SetLevelAsync(level);

    private async void OnPause(object sender, RoutedEventArgs e)
    {
        if (await _session.SendAsync(l => l.SetPausedAsync(_session.State?.Paused != true))) Number.FadeIn();
    }

    private void OnMenu(object sender, RoutedEventArgs e)
    {
        Show(MenuLayer, true);
        var first = _session.Selected is null ? KeepDesktop : OnlyGameDisplay;
        Dispatcher.BeginInvoke(() => first.Focus(), DispatcherPriority.Input);
    }

    private void OnMenuOutside(object sender, MouseButtonEventArgs e) => CloseMenu();

    private void CloseMenu()
    {
        if (MenuLayer.Visibility != Visibility.Visible) return;
        Show(MenuLayer, false);
        MenuButton.Focus();
    }

    private async void OnTry(object sender, RoutedEventArgs e)
    {
        CloseMenu();
        int level = _session.Level;
        if (!await _session.SendAsync(l => l.PreviewAsync(level, PreviewSeconds, CurrentDisplay()?.Id))) return;
        Restart(_previewing);
        RefreshLevel();
    }

    /// <summary>The slider moves during a preview: the display follows it.</summary>
    private async Task PreviewAgainAsync(int level)
    {
        if (_previewing.IsEnabled && await _session.SendAsync(l => l.PreviewAsync(level, PreviewSeconds, CurrentDisplay()?.Id))) Restart(_previewing);
    }

    private void EndPreview()
    {
        _previewing.Stop();
        RefreshLevel();
    }

    private async void OnOnlyGameDisplay(object sender, RoutedEventArgs e)
    {
        bool only = OnlyGameDisplay.IsChecked == true;
        _session.Flush();
        if (_session.Selected is not { } profile || _session.State is not { } state) return;
        await _session.SendAsync(l => l.SaveProfilesAsync(state.Profiles.Replace(profile, profile with { OnlyGameDisplay = only })));
    }

    private async void OnKeepDesktop(object sender, RoutedEventArgs e)
    {
        int? level = KeepDesktop.IsChecked == true ? null : Level.Min;
        _session.Flush();
        await _session.SendAsync(l => l.SetDesktopLevelAsync(level));
    }

    private async void OnRemove(object sender, RoutedEventArgs e)
    {
        CloseMenu();
        _session.Flush();
        if (_session.Selected is not { } removed || _session.State is not { } state) return;
        int place = state.Profiles.IndexOf(removed);
        if (!await _session.SendAsync(l => l.SaveProfilesAsync(state.Profiles.RemoveAt(place)))) return;
        ShowMessage($"{removed.DisplayName} removed", "Undo", async () =>
        {
            _session.Flush();
            if (_session.State is not { } current) return;
            if (await _session.SendAsync(l => l.SaveProfilesAsync(current.Profiles.Insert(Math.Min(place, current.Profiles.Length), removed)))) Select(removed.Id);
        });
        Restart(_undoing);
    }

    // ---------------------------------------------------------------- updates

    public async Task LookForUpdateAsync()
    {
        if (await Updates.FindAsync() is { } update) ShowUpdate(update);
    }

    internal void ShowUpdate(Update update)
    {
        _update = update;
        if (_session.State is { } state) RefreshStateMessage(state);
    }

    private async void InstallUpdate()
    {
        if (_update is not { } update) return;
        _update = null;
        _updating = true; // The window stays until the new version has started.
        ShowMessage($"Installing version {update.Version}");
        try
        {
            await Updates.InstallAsync(update, AppContext.BaseDirectory);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _updating = false;
            ShowMessage($"The update was not installed. {ex.Message}", "Open GitHub", () => OpenPage(Updates.Page));
            return;
        }
        // The new version is in place. Its agent can start only after the old one has put the displays back.
        _session.Flush();
        await _session.QuitAgentAsync();
        await OriginalProgram.WaitForEndAsync();
        _updating = false;
        try
        {
            CardWindow.StartWindow();
        }
        catch (Win32Exception ex)
        {
            ShowMessage($"Version {update.Version} is installed, but Windows did not start it. {ex.Message}", "Try again", CardWindow.StartWindow);
            return;
        }
        Close();
    }

    // ---------------------------------------------------------------- messages

    private void RefreshStateMessage(AgentState state)
    {
        (string? Text, string? Action, Action? Run)[] all =
        [
            (state.Error ?? state.Displays.FirstOrDefault(d => d.Error is not null)?.Error, null, null),
            (state.AnotherAutostart ? OtherStarts : null, "Start VibeShift instead", StartWithWindows),
            (_update is null ? null : $"Version {_update.Version} is available.", "Update", InstallUpdate),
            (state.Notice, null, null),
        ];
        var (text, action, run) = all.FirstOrDefault(m => m.Text is not null && !_dismissed.Contains(m.Text));
        bool visible = MessageBar.Visibility == Visibility.Visible, fromState = MessageBar.Tag is "state";
        if (text is null && visible && fromState) HideMessage();
        if (text is null || (visible && !fromState)) return;
        if (visible && MessageText.Text == text) return;
        ShowMessage(text, action, run);
        MessageBar.Tag = "state";
    }

    /// <summary>Without a connection there is nothing else to show, so the problem gets the whole window.</summary>
    internal void ShowProblem(string title, string text, string action, Action run)
    {
        Show(ConnectingText, false);
        if (_session.State is not null)
        {
            ShowMessage($"{title}. {text}", action, run);
            return;
        }
        (ProblemTitle.Text, ProblemText.Text, ProblemAction.Content, _messageAction) = (title, text, action, run);
        Show(ProblemPanel, true);
        Dim.Glide(OpacityProperty, 0.55);
        UIElementAutomationPeer.CreatePeerForElement(ProblemTitle)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void OnProblemAction(object sender, RoutedEventArgs e)
    {
        Show(ProblemPanel, false);
        _messageAction?.Invoke();
    }

    private void ShowMessage(string text, string? action = null, Action? run = null)
    {
        if (MessageBar.Visibility != Visibility.Visible) MessageBar.FadeIn();
        _undoing.Stop();
        MessageText.Text = text;
        _messageAction = run;
        MessageAction.Content = action;
        Show(MessageAction, action is not null);
        MessageBar.Tag = null;
        Show(MessageBar, true);
        // WPF does not announce changes on its own.
        UIElementAutomationPeer.CreatePeerForElement(MessageText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void HideMessage()
    {
        _undoing.Stop();
        _messageAction = null;
        MessageBar.Tag = null;
        Show(MessageBar, false);
    }

    private void OnDismissMessage(object sender, RoutedEventArgs e)
    {
        if (MessageBar.Tag is "state") _dismissed.Add(MessageText.Text);
        HideMessage();
    }

    private void OnMessageAction(object sender, RoutedEventArgs e)
    {
        var action = _messageAction;
        HideMessage();
        action?.Invoke();
    }

    // ---------------------------------------------------------------- the window itself

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        RefreshLevel(); // Only now it is known which display the window is on.
        if (Drawing.MayMove) Darkness.BeginAnimation(OpacityProperty, new DoubleAnimation(0.9, 0, TimeSpan.FromMilliseconds(150)) { FillBehavior = FillBehavior.Stop });
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (_session.State is null) return;
        LookForRunning(); // The user may have started the game in the meantime.
        Refresh();
    }

    private void OnCloseWindow(object sender, RoutedEventArgs e) => Close();

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    protected override void OnClosing(CancelEventArgs e)
    {
        e.Cancel = _updating;
        _session.Flush();
        base.OnClosing(e);
    }

    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);
        // On another monitor, the picture may have to change.
        if (CurrentDisplay()?.Id is var id && id == _lastDisplay) return;
        _lastDisplay = id;
        RefreshLevel();
    }

    private string? _lastDisplay;

    private void ComeToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Activate();
    }

    private void OnLink(object sender, RequestNavigateEventArgs e)
    {
        OpenPage(e.Uri.AbsoluteUri);
        e.Handled = true;
    }

    private static void OpenPage(string address)
    {
        using var _ = Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
    }

    private async void OnQuit(object sender, RoutedEventArgs e)
    {
        await _session.QuitAgentAsync();
        Close();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        nint window = new WindowInteropHelper(this).Handle;
        int round = 2; // DWMWCP_ROUND. Fails without harm before Windows 11.
        _ = DwmSetWindowAttribute(window, 33, ref round, sizeof(int));
        // Windows shows a new window before its first picture is there, and that would flash white. So it stays invisible
        // until then. Sometimes that is still a moment too early, so what is behind the picture has to be dark as well.
        HwndSource.FromHwnd(window).AddHook(PaintDark);
        Cloak(window, true);
        ContentRendered += (_, _) => Cloak(window, false);
        FitToMonitor(window);
    }

    private static void Cloak(nint window, bool on)
    {
        int value = on ? 1 : 0;
        _ = DwmSetWindowAttribute(window, 13, ref value, sizeof(int)); // DWMWA_CLOAK
    }

    private static nint PaintDark(nint window, int message, nint canvas, nint y, ref bool handled)
    {
        if (message != 0x0014) return 0; // WM_ERASEBKGND
        _ = FillRect(canvas, [0, 0, short.MaxValue, short.MaxValue], GetStockObject(4)); // BLACK_BRUSH
        handled = true;
        return 1;
    }

    /// <summary>Small screens with a large scale, such as 1366 x 768: shrinks instead of cutting off.</summary>
    private void FitToMonitor(nint window)
    {
        if (MonitorInfo.OfWindow(window) is not { } monitor) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        double workWidth = (monitor.WorkRight - monitor.WorkLeft) / dpi.DpiScaleX, workHeight = (monitor.WorkBottom - monitor.WorkTop) / dpi.DpiScaleY;
        double fit = Math.Min(workHeight / Height, workWidth / Width);
        if (fit >= 1) return;
        Root.LayoutTransform = new ScaleTransform(fit, fit);
        WindowChrome.GetWindowChrome(this).CaptionHeight *= fit;
        Width *= fit;
        Height *= fit;
        Left = monitor.WorkLeft / dpi.DpiScaleX + (workWidth - Width) / 2;
        Top = monitor.WorkTop / dpi.DpiScaleY + (workHeight - Height) / 2;
    }

    /// <summary>The display this window is on, or null if the agent does not know it.</summary>
    private DisplayState? CurrentDisplay()
    {
        nint window = new WindowInteropHelper(this).Handle;
        if (window == 0 || _session.State is not { } state) return null;
        return MonitorInfo.OfWindow(window) is { } monitor ? state.Displays.FirstOrDefault(d => d.DeviceName == monitor.DeviceName) : null;
    }

    private static void Show(UIElement element, bool visible) => element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    private static void Restart(DispatcherTimer timer)
    {
        timer.Stop();
        timer.Start();
    }

    [DllImport("user32.dll")]
    private static extern int AllowSetForegroundWindow(int processId);

    [DllImport("user32.dll")]
    private static extern int FillRect(nint canvas, int[] rectangle, nint brush);

    [DllImport("gdi32.dll")]
    private static extern nint GetStockObject(int number);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
