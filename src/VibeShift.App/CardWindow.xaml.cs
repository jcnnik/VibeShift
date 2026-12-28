using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using VibeShift.Ipc;
using VibeShift.Windows;

namespace VibeShift.App;

/// <summary>
/// The small card at the tray icon. A normal window that opens with a click and disappears as soon as something else gets
/// the focus. It never stays on top, so it cannot end up over a game.
/// <para>
/// Starting this program takes longer than anybody likes to wait after a click. So the agent starts it early, and it
/// stays hidden for a while after it was used. Then it ends.
/// </para>
/// </summary>
internal sealed partial class CardWindow : Window
{
    private const double Edge = 12, Shadow = 28, RowHeight = 46, MostRows = 6.5;

    /// <summary>Posted by the agent after a click on the tray icon, with its place in physical pixels.</summary>
    private const int ClickMessage = 0x8000 + 2;

    private readonly Session _session;
    private readonly DispatcherTimer _unused = new();
    private HashSet<string> _running = [];
    private bool _open, _closing;
    private long _hiddenAt = -1000;

    public CardWindow()
    {
        InitializeComponent();
        _session = new Session(() => Scale.IsDragging);
        _session.Changed += Refresh;
        _session.LevelChanged += RefreshLevel;
        _session.Refused += text => GameNote.Text = text;
        _session.Disconnected += _ => Close();
        _unused.Tick += (_, _) => Close();
        Face.SizeChanged += (_, _) => Face.Clip = new RectangleGeometry(new Rect(Face.RenderSize), 16, 16);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) HideCard(); };
        Closed += (_, _) => { _unused.Stop(); _session.Dispose(); };
    }

    /// <summary>Lists the running programs. The snapshot tool replaces it.</summary>
    internal Func<IReadOnlyList<RunningProgram>> ListRunning { get; set; } = RunningPrograms.List;

    /// <summary>For the snapshot tool, which does not leave the focus alone.</summary>
    internal bool KeepOpenForTest { get; set; }

    /// <returns>False if there is no agent to talk to.</returns>
    private async Task<bool> ConnectAsync()
    {
        AgentClient? client = null;
        try
        {
            client = await AgentClient.ConnectAsync(timeout: TimeSpan.FromSeconds(2));
            // Without a subscription the agent does not mistake the card for the window.
            Attach(new PipeAgentLink(client), await client.GetStateAsync());
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or AgentException or UnauthorizedAccessException)
        {
            client?.Dispose();
            return false;
        }
    }

    internal void Attach(IAgentLink link, AgentState state)
    {
        _running = ListRunning().Select(p => p.ExeName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _session.Attach(link, state, MainWindow.FirstChoice(state, _running));
    }

    private void Refresh()
    {
        if (_session.State is not { } state) return;
        string pause = state.Paused ? "Resume" : "Pause";
        PauseButton.ToolTip = pause;
        AutomationProperties.SetName(PauseButton, pause);
        Symbols.ShowPause(PauseSymbol, state.Paused);
        var look = GameLook.Of(_session.Selected);
        if (!look.Equals(Badge.Tag)) // The agent reports every step of the slider, and a new icon each time would flicker.
        {
            Badge.Tag = look;
            Badge.Content = look.Badge(34);
        }
        FillGames(state);
        RefreshLevel();
    }

    private void RefreshLevel()
    {
        if (_session.State is not { } state) return;
        var profile = _session.Selected;
        int level = _session.Level;
        bool untouched = _session.DesktopUntouched, lit = !state.Paused && !untouched;
        var look = GameLook.Of(profile);
        Resources["Accent"] = Drawing.Brush(look.Main);

        GameName.Text = profile?.DisplayName ?? "Desktop";
        GameNote.Text = state.Error ?? (state.Paused ? "Paused" : profile is null ? "When no game is in front" : _running.Contains(profile.ExeName) ? "Running now" : "Not running");
        Visibility(Number, !untouched);
        Visibility(Unchanged, untouched);
        Number.Show(level, look.Main, (level - 50) / 50.0, lit);
        if (!Scale.IsDragging) Scale.Value = level;
        Scale.Show(look.Main, look.Second, lit);
        AutomationProperties.SetName(Scale, $"Vibrance for {profile?.DisplayName ?? "the desktop"}");
        foreach (Button row in Games.Children)
        {
            if (((string?)row.Tag ?? "") == (profile?.Id ?? "") && row.Content is DockPanel { Children: [TextBlock number, ..] }) number.Text = untouched ? "" : Level.Shown(level).ToString();
        }

        int shownAt = state.Displays.FirstOrDefault(d => d.Primary)?.Level ?? state.DesktopLevel ?? Level.Min;
        Street.Glide(StreetPicture.RightFactorProperty, state.Paused || profile is null ? 1 : PictureMath.Relative(level, shownAt), Scale.IsDragging || !IsVisible ? 0 : 200);
        Dim.Glide(OpacityProperty, state.Paused ? 0.45 : 0, IsVisible ? 200 : 0);
    }

    private void FillGames(AgentState state)
    {
        MainWindow.Fill(Games, $"{_session.SelectedId}|{state.DesktopLevel is null}|{string.Join('|', state.Profiles.Select(p => p.Id + p.DisplayName))}", () =>
        {
            Games.Children.Add(Row(null, state.DesktopLevel));
            foreach (var profile in state.Profiles) Games.Children.Add(Row(profile, profile.Level));
        });
    }

    private Button Row(Profile? profile, int? level)
    {
        var look = GameLook.Of(profile);
        string name = profile?.DisplayName ?? "Desktop";
        var number = new TextBlock { Text = level is int shown ? Level.Shown(shown).ToString() : "", FontSize = 19, VerticalAlignment = VerticalAlignment.Center };
        number.SetResourceReference(TextBlock.FontFamilyProperty, "NeonFont");
        DockPanel.SetDock(number, Dock.Right);
        var badge = look.Badge(26);
        badge.Margin = new Thickness(0, 0, 12, 0);
        var content = new DockPanel { Width = 332 };
        content.Children.Add(number);
        content.Children.Add(badge);
        content.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 12, 0) });

        var row = new Button { Content = content, Tag = profile?.Id, Margin = new Thickness(0, 0, 0, 2) };
        row.SetResourceReference(StyleProperty, "RowButton");
        row.Height = RowHeight - 2;
        bool selected = profile?.Id == _session.SelectedId;
        if (selected) row.Background = Drawing.Brush(look.Main, 0.16);
        AutomationProperties.SetName(row, name);
        AutomationProperties.SetItemStatus(row, selected ? "selected" : "");
        row.Click += (_, _) => { if (_session.Select(profile?.Id)) Number.FadeIn(); };
        return row;
    }

    private async void OnLevelMoved(int level) => await _session.SetLevelAsync(level);

    private async void OnPause(object sender, RoutedEventArgs e)
    {
        if (await _session.SendAsync(l => l.SetPausedAsync(_session.State?.Paused != true))) Number.FadeIn();
    }

    private void OnList(object sender, RoutedEventArgs e)
    {
        bool open = ListButton.IsChecked == true;
        double height = Math.Min(Games.Children.Count, MostRows) * RowHeight + (Games.Children.Count > MostRows ? 0 : 8);
        Turn.Angle = open ? 180 : 0;
        LetKeysIntoList(open);
        // Automatic would show it for a moment while the list opens or closes.
        ListArea.VerticalScrollBarVisibility = open && Games.Children.Count > MostRows ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden;
        ListArea.Glide(HeightProperty, open ? height : 0, 110);
    }

    /// <summary>The closed list is only zero pixels high, so the Tab key would still find its rows.</summary>
    private void LetKeysIntoList(bool open)
    {
        var mode = open ? KeyboardNavigationMode.Continue : KeyboardNavigationMode.None;
        KeyboardNavigation.SetTabNavigation(Games, mode);
        KeyboardNavigation.SetDirectionalNavigation(Games, mode);
    }

    private void OnOpenWindow(object sender, RoutedEventArgs e)
    {
        StartWindow();
        HideCard();
    }

    /// <summary>Starts the window. If there is one already, that one comes to the front.</summary>
    public static void StartWindow()
    {
        using var _ = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false });
    }

    // ---------------------------------------------------------------- the window itself

    /// <summary>Draws the card once where nobody can see it, then waits for the click.</summary>
    public void Prepare()
    {
        nint window = new WindowInteropHelper(this).EnsureHandle();
        HwndSource.FromHwnd(window).AddHook(OnMessage);
        SetWindowPos(window, 0, -32000, -32000, 0, 0, KeepSize | KeepOrder | StayInactive);
        ContentRendered += (_, _) => { if (!_open) Hide(); };
        ShowActivated = false;
        Show();
        _unused.Interval = TimeSpan.FromSeconds(10); // The mouse may only have passed by.
        _unused.Start();
    }

    private nint OnMessage(nint window, int message, nint x, nint y, ref bool handled)
    {
        if (message != ClickMessage) return 0;
        handled = true;
        Toggle((int)x, (int)y);
        return 0;
    }

    private async void Toggle(int x, int y)
    {
        if (_open)
        {
            HideCard(); // Usually hidden already. This is for a card that never got the focus.
            return;
        }
        // The very click that is meant to close the card takes the focus away first. It must not open it again.
        if (Environment.TickCount64 - _hiddenAt < 300) return;
        _open = true;
        _unused.Stop();
        bool connected = await ConnectAsync();
        if (_closing) return;
        if (connected)
        {
            OpenAt(x, y);
            HideIconMenu();
            if (await Updates.FindAsync() is { } update) ShowUpdate(update);
            return;
        }
        StartWindow(); // It has the room to explain what is wrong.
        Close();
    }

    /// <param name="x">Where the tray icon is, in physical pixels.</param>
    internal void OpenAt(int x, int y)
    {
        _open = true;
        _unused.Stop();
        Place(x, y);
        Root.Visibility = System.Windows.Visibility.Visible;
        Show();
        Activate();
        Scale.Focus();
        if (!Drawing.MayMove) return;
        Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(80)) { FillBehavior = FillBehavior.Stop });
        Rise.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(Root.VerticalAlignment == VerticalAlignment.Bottom ? 10 : -10, 0, TimeSpan.FromMilliseconds(120)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    /// <summary>
    /// The menu with the hidden icons closes once the card has the focus, but it takes half a second and lies over the
    /// card until then. So it is moved out of sight. Hiding it would leave its button in the taskbar pressed, because Windows
    /// would not notice. The next time it opens, Windows puts it back in its place.
    /// </summary>
    private void HideIconMenu()
    {
        if (GetForegroundWindow() == new WindowInteropHelper(this).Handle && FindWindowW("TopLevelWindowForOverflowXamlIsland", null) is var menu and not 0) _ = SetWindowPos(menu, 0, -32000, -32000, 0, 0, KeepSize | KeepOrder | StayInactive | DoNotWait);
    }

    internal void ShowUpdate(Update update)
    {
        UpdateRow.Content = $"Version {update.Version} is available";
        Visibility(UpdateRow, true);
    }

    internal void HideCard()
    {
        if (!_open) return;
        _open = false;
        _hiddenAt = Environment.TickCount64;
        _session.Flush();
        // Windows shows the last picture again when the card comes back, so that one has to be empty.
        Root.Visibility = System.Windows.Visibility.Hidden;
        Dispatcher.BeginInvoke(() =>
        {
            if (_open || _closing) return;
            Hide();
            _session.Detach();
            ListButton.IsChecked = false;
            Turn.Angle = 0;
            LetKeysIntoList(false);
            ListArea.Glide(HeightProperty, 0, 0);
            _unused.Interval = TimeSpan.FromMinutes(1);
            _unused.Start();
        }, DispatcherPriority.ContextIdle);
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        if (!KeepOpenForTest) HideCard();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _closing = true;
        _open = false; // Closing takes the focus away, which must not hide it as well.
        _session.Flush();
        base.OnClosing(e);
    }

    /// <summary>Next to the icon, inside of what the taskbar leaves free. Opens downwards if the taskbar is at the top.</summary>
    private void Place(int x, int y)
    {
        if (MonitorInfo.At(x, y) is not { } monitor) return;
        nint window = new WindowInteropHelper(this).EnsureHandle();
        SetWindowPos(window, 0, monitor.WorkLeft, monitor.WorkTop, 0, 0, KeepSize | KeepOrder | StayInactive); // Takes over the scale of that monitor.
        var dpi = VisualTreeHelper.GetDpi(this);
        double scale = dpi.DpiScaleX, workHeight = (monitor.WorkBottom - monitor.WorkTop) / scale;
        bool top = y < (monitor.Top + monitor.Bottom) / 2;
        Root.VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom;

        double card = Face.Width, width = card + 2 * Shadow, height = Math.Min(800, workHeight - 2 * Edge + 2 * Shadow);
        double left = Math.Clamp(x / scale - card / 2, monitor.WorkLeft / scale + Edge, Math.Max(monitor.WorkLeft / scale + Edge, monitor.WorkRight / scale - Edge - card)) - Shadow;
        double upper = top ? monitor.WorkTop / scale + Edge - Shadow : monitor.WorkBottom / scale - Edge + Shadow - height;
        SetWindowPos(window, 0, (int)(left * scale), (int)(upper * scale), (int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale), KeepOrder | StayInactive);
    }

    private static new void Visibility(UIElement element, bool visible) => element.Visibility = visible ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

    private const uint KeepSize = 1, KeepOrder = 4, StayInactive = 16, DoNotWait = 0x4000;

    [DllImport("user32.dll")]
    private static extern int SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowW(string className, string? title);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();
}
