using System.ComponentModel;
using System.Diagnostics;
using System.IO;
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
using VibranceGui.Ipc;

namespace VibranceGui.App;

/// <summary>
/// Shows the state of the agent and sends it what the user changes. Everything visible is set in <see cref="Refresh"/>,
/// from the last state, so there is one place that decides what the window looks like.
/// </summary>
internal sealed partial class MainWindow : Window
{
    private const int PreviewSeconds = 3;

    private readonly Session _session;
    private readonly DispatcherTimer _previewing, _undoing;
    private readonly Dictionary<string, TextBlock> _tileLevels = [];
    private HashSet<string> _runningNames = [];
    private string? _dismissed;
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
        AgentClient? client = null;
        try
        {
            Show(ConnectingText, _session.State is null);
            _session.Detach();
            _ = AllowSetForegroundWindow(-1); // The other window is in the background and could only blink.
            client = await AgentClient.ConnectAsync(PipeAgentLink.StartAgent);
            if (await client.ShowOtherWindowAsync())
            {
                client.Dispose();
                return false;
            }
            Attach(new PipeAgentLink(client), await client.SubscribeAsync());
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or AgentException or Win32Exception or UnauthorizedAccessException)
        {
            client?.Dispose();
            string text = ex switch
            {
                UnauthorizedAccessException => "The background part of vibranceGUI runs as administrator. Quit it from the tray and start it normally.",
                // The agent does not start while the original runs, because both would fight over the displays.
                TimeoutException => "The background part of vibranceGUI does not start. If the original vibranceGUI is running, quit it first.",
                _ => $"No connection to the background part of vibranceGUI. {ex.Message}",
            };
            ConnectingText.Visibility = Visibility.Collapsed;
            ShowMessage(text, "Try again", Reconnect);
        }
        return true;
    }

    private async void Reconnect()
    {
        if (!await ConnectAsync()) Close();
    }

    internal void Attach(IAgentLink link, AgentState state)
    {
        HideMessage();
        LookForRunning();
        _session.Attach(link, state, FirstChoice(state, _runningNames));
        Number.Flicker();
    }

    /// <summary>The game that is played, or one that runs, or the first one.</summary>
    internal static string? FirstChoice(AgentState state, HashSet<string> running) =>
        state.ActiveProfileId ?? (state.Profiles.FirstOrDefault(p => running.Contains(p.ExeName)) ?? state.Profiles.FirstOrDefault())?.Id;

    private void OnDisconnected(bool planned)
    {
        if (planned) Close();
        else ShowMessage("The background part of vibranceGUI has stopped.", "Start again", Reconnect);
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
        string pause = state.Paused ? "Resume" : "Pause";
        PauseButton.ToolTip = pause;
        AutomationProperties.SetName(PauseButton, pause);
        Symbols.ShowPause(PauseSymbol, state.Paused);
        if (empty) FillSuggestions();
        else FillTiles(state);

        RefreshLevel();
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
        if (_tileLevels.TryGetValue(profile?.Id ?? "", out var tile)) tile.Text = untouched ? "" : level.ToString();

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
        Line.Show(look.Main, "Desktop", name);
        Dim.Glide(OpacityProperty, state.Paused ? 0.42 : empty ? 0.55 : 0);
        Floor.Fill = new RadialGradientBrush(look.Main, Color.FromArgb(0, look.Main.R, look.Main.G, look.Main.B)).Frozen();
        Floor.Glide(OpacityProperty, empty || !lit ? 0 : 0.10 + strength * 0.24);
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
        foreach (var profile in state.Profiles) _tileLevels[profile.Id].Text = profile.Level.ToString();
        _tileLevels[""].Text = state.DesktopLevel?.ToString() ?? "";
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
        var layers = new Grid();
        if (selected)
        {
            if (lit) layers.Children.Add(new Border { CornerRadius = new CornerRadius(14), Background = Drawing.Brush(look.Main), Opacity = 0.45, Effect = Drawing.Blur(26) });
            var ground = Color.FromRgb(0x11, 0x0e, 0x22);
            var tint = PictureMath.Mix((ground.R, ground.G, ground.B), (look.Main.R, look.Main.G, look.Main.B), 0.3);
            face.Background = Drawing.Slanted(Color.FromRgb(tint.R, tint.G, tint.B), ground);
            face.BorderBrush = Drawing.Brush(look.Main);
        }
        else
        {
            face.SetResourceReference(Border.BackgroundProperty, "Glass");
            face.SetResourceReference(Border.BorderBrushProperty, "Line");
        }
        layers.Children.Add(face);

        var button = new Button { Content = layers, Width = 134, Margin = new Thickness(0, 0, 10, 0) };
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
        if (_session.Select(profileId)) Number.Flicker();
    }

    private void OnLineMoved(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (Street?.Split is not null) Street.Split = Line.Position;
    }

    /// <summary>The picture gives way a little to the mouse, which makes it look deep.</summary>
    private void OnTilt(object sender, MouseEventArgs e)
    {
        if (!Drawing.MayMove || Line.IsMouseCaptured || Scale.IsDragging) return;
        var at = e.GetPosition(Root);
        Street.Shift = new Vector((at.X / Root.Width - 0.5) * -14, (at.Y / Root.Height - 0.5) * -9);
    }

    // ---------------------------------------------------------------- what the user does

    private async void OnLevelMoved(int level) => await _session.SetLevelAsync(level);

    private async void OnPause(object sender, RoutedEventArgs e)
    {
        if (await _session.SendAsync(l => l.SetPausedAsync(_session.State?.Paused != true))) Number.Flicker();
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

    // ---------------------------------------------------------------- messages

    private void RefreshStateMessage(AgentState state)
    {
        string? text = state.Error ?? state.Displays.FirstOrDefault(d => d.Error is not null)?.Error ?? state.Notice;
        bool visible = MessageBar.Visibility == Visibility.Visible, fromState = MessageBar.Tag is "state";
        if (text is null && visible && fromState) HideMessage();
        if (text is null || text == _dismissed || (visible && !fromState)) return;
        if (visible && MessageText.Text == text) return;
        ShowMessage(text);
        MessageBar.Tag = "state";
    }

    private void ShowMessage(string text, string? action = null, Action? run = null)
    {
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
        if (MessageBar.Tag is "state") _dismissed = MessageText.Text;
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
        LetItRain();
        if (!Drawing.MayMove) return;
        var power = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(1100), FillBehavior = FillBehavior.Stop };
        foreach (var (opacity, percent) in new[] { (0.92, 0), (0.35, 9), (0.85, 13), (0.2, 24), (0.6, 29), (0, 48) })
            power.KeyFrames.Add(new LinearDoubleKeyFrame(opacity, KeyTime.FromPercent(percent / 100.0)));
        Darkness.BeginAnimation(OpacityProperty, power);
    }

    /// <summary>Only while somebody can see it.</summary>
    private void LetItRain()
    {
        Show(Drops, WindowSettings.Rain && Drawing.MayMove);
        Drops.Falling = WindowSettings.Rain && IsActive && WindowState != WindowState.Minimized;
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        LetItRain();
        if (_session.State is null) return;
        LookForRunning(); // The user may have started the game in the meantime.
        Refresh();
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        LetItRain();
    }

    private void OnCloseWindow(object sender, RoutedEventArgs e) => Close();

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    protected override void OnClosing(CancelEventArgs e)
    {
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
        using var _ = Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        e.Handled = true;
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
        FitToMonitor(window);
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

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
