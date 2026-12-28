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
using VibranceGui.Ipc;
using VibranceGui.Windows;

namespace VibranceGui.App;

/// <summary>
/// The small card at the tray icon. A normal window that opens with a click and closes as soon as something else gets
/// the focus. It never stays on top, so it cannot end up over a game.
/// </summary>
internal sealed partial class CardWindow : Window
{
    private const double Edge = 12, Glow = 44, RowHeight = 46, MostRows = 6.5;

    private readonly Session _session;
    private readonly int _x, _y;
    private HashSet<string> _running = [];
    private bool _closing;

    /// <param name="x">Where the tray icon is, in physical pixels.</param>
    public CardWindow(int x, int y)
    {
        (_x, _y) = (x, y);
        InitializeComponent();
        _session = new Session(() => Scale.IsDragging);
        _session.Changed += Refresh;
        _session.LevelChanged += RefreshLevel;
        _session.Refused += text => GameNote.Text = text;
        _session.Disconnected += _ => Close();
        SourceInitialized += (_, _) => Place();
        Loaded += OnLoaded;
        Face.SizeChanged += (_, _) => Face.Clip = new RectangleGeometry(new Rect(Face.RenderSize), 16, 16);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Closed += (_, _) => _session.Dispose();
    }

    /// <summary>Lists the running programs. The snapshot tool replaces it.</summary>
    internal Func<IReadOnlyList<RunningProgram>> ListRunning { get; set; } = RunningPrograms.List;

    /// <summary>For the snapshot tool, which does not leave the focus alone.</summary>
    internal bool KeepOpenForTest { get; set; }

    /// <returns>False if there is no agent to talk to.</returns>
    public async Task<bool> ConnectAsync()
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
        Badge.Content = GameLook.Of(_session.Selected).Badge(34);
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
            if (((string?)row.Tag ?? "") == (profile?.Id ?? "") && row.Content is DockPanel { Children: [TextBlock number, ..] }) number.Text = untouched ? "" : level.ToString();
        }

        int shownAt = state.Displays.FirstOrDefault(d => d.Primary)?.Level ?? state.DesktopLevel ?? Level.Min;
        Street.Glide(StreetPicture.RightFactorProperty, state.Paused || profile is null ? 1 : PictureMath.Relative(level, shownAt), Scale.IsDragging || !IsLoaded ? 0 : 450);
        Dim.Glide(OpacityProperty, state.Paused ? 0.45 : 0);
        Halo.Glide(OpacityProperty, lit ? 0.3 : 0);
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
        var number = new TextBlock { Text = level?.ToString() ?? "", FontSize = 19, VerticalAlignment = VerticalAlignment.Center };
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
        if (selected) row.Background = new LinearGradientBrush(Color.FromArgb(0x4d, look.Main.R, look.Main.G, look.Main.B), Color.FromArgb(0x1c, look.Main.R, look.Main.G, look.Main.B), 0).Frozen();
        AutomationProperties.SetName(row, name);
        AutomationProperties.SetItemStatus(row, selected ? "selected" : "");
        row.Click += (_, _) => { if (_session.Select(profile?.Id)) Number.Flicker(); };
        return row;
    }

    private async void OnLevelMoved(int level) => await _session.SetLevelAsync(level);

    private async void OnPause(object sender, RoutedEventArgs e)
    {
        if (await _session.SendAsync(l => l.SetPausedAsync(_session.State?.Paused != true))) Number.Flicker();
    }

    private void OnList(object sender, RoutedEventArgs e)
    {
        bool open = ListButton.IsChecked == true;
        double height = Math.Min(Games.Children.Count, MostRows) * RowHeight + (Games.Children.Count > MostRows ? 0 : 8);
        Turn.Angle = open ? 180 : 0;
        ListArea.Glide(HeightProperty, open ? height : 0, 320);
    }

    private void OnOpenWindow(object sender, RoutedEventArgs e)
    {
        StartWindow();
        Close();
    }

    /// <summary>Starts the window. If there is one already, that one comes to the front.</summary>
    public static void StartWindow()
    {
        using var _ = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false });
    }

    // ---------------------------------------------------------------- the window itself

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Drops.Falling = WindowSettings.Rain;
        Visibility(Drops, WindowSettings.Rain && Drawing.MayMove);
        Activate();
        Scale.Focus();
        if (!Drawing.MayMove) return;
        Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { FillBehavior = FillBehavior.Stop });
        Rise.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(Root.VerticalAlignment == VerticalAlignment.Bottom ? 26 : -26, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        Number.Flicker();
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        if (!_closing && !KeepOpenForTest) Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _closing = true; // Closing takes the focus away, which must not close it a second time.
        _session.Flush();
        base.OnClosing(e);
    }

    /// <summary>Next to the icon, inside of what the taskbar leaves free. Opens downwards if the taskbar is at the top.</summary>
    private void Place()
    {
        if (MonitorInfo.At(_x, _y) is not { } monitor) return;
        nint window = new WindowInteropHelper(this).Handle;
        const uint keepSize = 1, keepOrder = 4, stayInactive = 16;
        SetWindowPos(window, 0, monitor.WorkLeft, monitor.WorkTop, 0, 0, keepSize | keepOrder | stayInactive); // Takes over the scale of that monitor.
        var dpi = VisualTreeHelper.GetDpi(this);
        double scale = dpi.DpiScaleX, workHeight = (monitor.WorkBottom - monitor.WorkTop) / scale;
        bool top = _y < (monitor.Top + monitor.Bottom) / 2;
        Root.VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom;

        double card = Face.Width, width = card + 2 * Glow, height = Math.Min(800, workHeight - 2 * Edge + 2 * Glow);
        double left = Math.Clamp(_x / scale - card / 2, monitor.WorkLeft / scale + Edge, Math.Max(monitor.WorkLeft / scale + Edge, monitor.WorkRight / scale - Edge - card)) - Glow;
        double y = top ? monitor.WorkTop / scale + Edge - Glow : monitor.WorkBottom / scale - Edge + Glow - height;
        SetWindowPos(window, 0, (int)(left * scale), (int)(y * scale), (int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale), keepOrder | stayInactive);
    }

    private static new void Visibility(UIElement element, bool visible) => element.Visibility = visible ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

    [DllImport("user32.dll")]
    private static extern int SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
