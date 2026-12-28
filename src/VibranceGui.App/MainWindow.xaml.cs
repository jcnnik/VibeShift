using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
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
    private const int VisibleTabs = 5;
    private const int PreviewSeconds = 3;

    private readonly DispatcherTimer _editing, _previewing;
    private IAgentLink? _link;
    private AgentState? _state;

    /// <summary>Profile on display, or null for the desktop.</summary>
    private string? _selected;

    /// <summary>What the user just set. Counts more than the agent's state until the changes have settled.</summary>
    private int? _edited;
    private int? _unsent;
    private bool _sending;
    private string? _dismissed;
    private Action? _messageAction;

    public MainWindow()
    {
        InitializeComponent();
        _editing = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _editing.Tick += (_, _) => EndEditing();
        _previewing = new DispatcherTimer { Interval = TimeSpan.FromSeconds(PreviewSeconds) };
        _previewing.Tick += (_, _) => EndPreview();
        SourceInitialized += OnSourceInitialized;
        Loaded += (_, _) => RefreshLevel(); // Only now it is known which display the window is on.
        PreviewKeyDown += OnWindowKey;
        Closed += (_, _) => _link?.Dispose();
    }

    private Profile? Selected => _state?.Profiles.FirstOrDefault(p => p.Id == _selected);

    // ---------------------------------------------------------------- connection

    /// <returns>False if another window is open already and this one is not needed.</returns>
    public async Task<bool> ConnectAsync()
    {
        AgentClient? client = null;
        try
        {
            Show(ConnectingText, _state is null);
            // Otherwise the agent would still count this window and call it the other one.
            _link?.Dispose();
            _link = null;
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
        _link?.Dispose();
        _link = link;
        link.StateChanged += Accept;
        link.ShowRequested += ComeToFront;
        link.Disconnected += OnDisconnected;
        HideMessage();
        _selected = state.ActiveProfileId ?? (state.Profiles.IsEmpty ? null : state.Profiles[0].Id);
        Accept(state);
    }

    private void OnDisconnected(bool planned)
    {
        if (planned) Close();
        else ShowMessage("The background part of vibranceGUI has stopped.", "Start again", Reconnect);
    }

    private void Accept(AgentState state)
    {
        _state = state;
        Refresh();
    }

    /// <summary>Sends one change. Problems end up in the message bar, never in an exception.</summary>
    private async Task<bool> SendAsync(Func<IAgentLink, Task<AgentState>> change)
    {
        if (_link is not { } link)
        {
            OnDisconnected(planned: false);
            return false;
        }
        try
        {
            Accept(await change(link));
            return true;
        }
        catch (AgentException ex)
        {
            Refresh();
            ShowMessage(ex.Message);
        }
        catch (IOException)
        {
            // Said here as well: an agent that hangs does not close the connection.
            if (_link == link) OnDisconnected(planned: false);
        }
        return false;
    }

    // ---------------------------------------------------------------- what is visible

    private void Refresh()
    {
        if (_state is not { } state) return;
        ConnectingText.Visibility = Visibility.Collapsed;
        if (_selected is not null && Selected is null) _selected = state.Profiles.IsEmpty ? null : state.Profiles[0].Id;

        bool empty = state.Profiles.IsEmpty;
        Show(LevelPanel, !empty);
        Show(EmptyPanel, empty);
        Show(PauseButton, !empty);
        PauseButton.Content = state.Paused ? "Resume" : "Pause";
        if (empty) FillSuggestions();
        else FillTabs(state);

        RefreshLevel();
        RefreshSheet();
        RefreshStateMessage(state);
    }

    /// <summary>The number, the scale and the picture. Runs on every step of the slider.</summary>
    private void RefreshLevel()
    {
        if (_state is not { } state) return;
        var profile = Selected;
        bool desktopUntouched = profile is null && state.DesktopLevel is null && _edited is null;
        int level = _edited ?? profile?.Level ?? state.DesktopLevel ?? Level.Min;

        Show(LevelNumber, !desktopUntouched);
        Show(LevelUnchanged, desktopUntouched);
        LevelText.Text = level.ToString();
        if (!Scale.IsDragging) Scale.Value = level;
        Scale.IsEnabled = !desktopUntouched;
        AutomationProperties.SetName(Scale, $"Vibrance for {profile?.DisplayName ?? "the desktop"}");

        Show(OnlyGameDisplay, profile is not null);
        Show(KeepDesktop, profile is null);
        OnlyGameDisplay.IsChecked = profile?.OnlyGameDisplay;
        KeepDesktop.IsChecked = state.DesktopLevel is null;

        bool previewing = _previewing.IsEnabled;
        TryButton.Content = previewing ? $"Showing for {PreviewSeconds} seconds" : "Try it on this display";
        TryButton.IsEnabled = !desktopUntouched && CurrentDisplay() is null or { SupportsVibrance: true };

        // The display already shows this window with its own level. The picture only adds what is missing.
        bool comparing = profile is not null;
        int shownAt = CurrentDisplay() is { SupportsVibrance: true } display ? display.Level : state.DesktopLevel ?? Level.Min;
        double factor = previewing || !comparing || state.Paused ? 1 : PictureMath.Relative(level, shownAt);
        Picture.Show(comparing, factor);
        Show(LeftCaption, comparing);
        Show(RightCaption, comparing);
        LeftCaption.Text = previewing ? "On your display now" : state.DesktopLevel is int desktop ? $"Desktop {desktop}%" : "Desktop";
        RightCaption.Text = state.Paused ? "Paused" : $"{profile?.DisplayName} {level}%";
    }

    private void FillTabs(AgentState state)
    {
        // The selected game stays visible: it takes the last place if it would not fit.
        var shown = state.Profiles.Take(VisibleTabs - 1).ToList();
        if (Selected is { } selected && !shown.Contains(selected)) shown[^1] = selected;
        int hidden = state.Profiles.Length - shown.Count;

        Fill(Tabs, $"{_selected}|{state.ActiveProfileId}|{hidden}|{string.Join('|', shown.Select(p => p.Id + p.DisplayName))}", () =>
        {
            Tabs.Children.Add(Tab("Desktop", false, _selected is null, () => Select(null)));
            foreach (var profile in shown)
                Tabs.Children.Add(Tab(profile.DisplayName, profile.Id == state.ActiveProfileId, profile.Id == _selected, () => Select(profile.Id)));
            var more = TextButton(hidden > 0 ? $"{hidden} more" : "Edit list", "PlainButton", () => OpenSheet(GamesSheet));
            more.SetResourceReference(ForegroundProperty, "Mute");
            Tabs.Children.Add(more);
        });
    }

    private static Button Tab(string name, bool playing, bool selected, Action choose)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new TextBlock { Text = name, MaxWidth = 110, TextTrimming = TextTrimming.CharacterEllipsis });
        if (playing)
        {
            var note = new TextBlock { Text = "playing", FontSize = 13, FontWeight = FontWeights.Normal, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            note.SetResourceReference(TextBlock.ForegroundProperty, selected ? "OnInkMute" : "Mute");
            content.Children.Add(note);
        }
        var button = new Button { Content = content, Margin = new Thickness(0, 0, 4, 0) };
        button.SetResourceReference(StyleProperty, selected ? "InkButton" : "PlainButton");
        AutomationProperties.SetName(button, playing ? $"{name}, playing" : name);
        AutomationProperties.SetItemStatus(button, selected ? "selected" : "");
        button.Click += (_, _) => choose();
        return button;
    }

    private void Select(string? profileId)
    {
        if (_selected == profileId) return;
        FlushLevel();
        _selected = profileId;
        Refresh();
    }

    // ---------------------------------------------------------------- the level

    private async void OnLevelMoved(int level)
    {
        _edited = _unsent = level;
        Restart(_editing);
        RefreshLevel();
        await SendLevelsAsync();
    }

    /// <summary>
    /// Sends the newest level. While one is on its way, the ones in between are dropped, so a fast drag cannot queue
    /// up work.
    /// </summary>
    private async Task SendLevelsAsync()
    {
        if (_sending) return;
        _sending = true;
        try
        {
            while (_unsent is int level && _link is { } link)
            {
                _unsent = null;
                string? profile = _selected;
                if (_previewing.IsEnabled && await SendAsync(l => l.PreviewAsync(level, PreviewSeconds, CurrentDisplay()?.Id))) Restart(_previewing);
                if (!await SendAsync(l => profile is null ? l.SetDesktopLevelAsync(level) : l.SetProfileLevelAsync(profile, level))) break;
            }
        }
        finally
        {
            _sending = false;
        }
    }

    private void EndEditing()
    {
        if (Scale.IsDragging || _sending) return; // Ticks again.
        _editing.Stop();
        _edited = null;
        RefreshLevel();
    }

    /// <summary>
    /// Before something else gets selected or the list is saved: the last level still belongs to the old selection, and
    /// the list must contain it even if the agent has not answered yet.
    /// </summary>
    private void FlushLevel()
    {
        if (_edited is int edited && _state is { } state)
        {
            _state = Selected is { } current
                ? state with { Profiles = state.Profiles.Replace(current, current with { Level = edited }) }
                : state with { DesktopLevel = edited };
        }
        if (_unsent is int level && _link is not null)
        {
            string? profile = _selected;
            _ = SendAsync(l => profile is null ? l.SetDesktopLevelAsync(level) : l.SetProfileLevelAsync(profile, level));
        }
        _unsent = _edited = null;
        _editing.Stop();
    }

    private async void OnTry(object sender, RoutedEventArgs e)
    {
        int level = _edited ?? Selected?.Level ?? _state?.DesktopLevel ?? Level.Min;
        if (!await SendAsync(l => l.PreviewAsync(level, PreviewSeconds, CurrentDisplay()?.Id))) return;
        Restart(_previewing);
        RefreshLevel();
    }

    private void EndPreview()
    {
        _previewing.Stop();
        RefreshLevel();
    }

    private async void OnPause(object sender, RoutedEventArgs e) => await SendAsync(l => l.SetPausedAsync(_state?.Paused != true));

    private async void OnOnlyGameDisplay(object sender, RoutedEventArgs e)
    {
        FlushLevel();
        if (Selected is not { } profile || _state is not { } state) return;
        var changed = profile with { OnlyGameDisplay = OnlyGameDisplay.IsChecked == true };
        await SendAsync(l => l.SaveProfilesAsync(state.Profiles.Replace(profile, changed)));
    }

    private async void OnKeepDesktop(object sender, RoutedEventArgs e)
    {
        FlushLevel();
        int? level = KeepDesktop.IsChecked == true ? null : Level.Min;
        await SendAsync(l => l.SetDesktopLevelAsync(level));
    }

    // ---------------------------------------------------------------- messages

    private void RefreshStateMessage(AgentState state)
    {
        string? text = state.Error ?? state.Displays.FirstOrDefault(d => d.Error is not null)?.Error ?? state.Notice;
        bool visible = MessageBar.Visibility == Visibility.Visible, fromState = MessageBar.Tag is "state";
        if (text is null && visible && fromState) HideMessage();
        if (text is null || text == _dismissed || (visible && !fromState)) return;
        ShowMessage(text);
        MessageBar.Tag = "state";
    }

    private void ShowMessage(string text, string? action = null, Action? run = null)
    {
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

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (_state is not { Profiles.IsEmpty: true }) return;
        _suggested = false; // The user may have started the game in the meantime.
        Refresh();
    }

    private void OnCloseWindow(object sender, RoutedEventArgs e) => Close();

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    protected override void OnClosing(CancelEventArgs e)
    {
        FlushLevel();
        base.OnClosing(e);
    }

    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);
        // On another monitor, the picture and the button may have to change.
        if (_state is not null) RefreshLevel();
    }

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
        try
        {
            if (_link is { } link) await link.QuitAsync();
        }
        catch (Exception ex) when (ex is IOException or AgentException)
        {
            // It is gone already, which is what the user wanted.
        }
        Close();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var source = (HwndSource)PresentationSource.FromVisual(this)!;
        source.AddHook(OnWindowMessage);
        int round = 2; // DWMWCP_ROUND. Fails without harm before Windows 11.
        _ = DwmSetWindowAttribute(source.Handle, 33, ref round, sizeof(int));

        FitToMonitor(source.Handle);
    }

    /// <summary>Small screens with a large scale, such as 1366 x 768: shrinks instead of cutting off.</summary>
    private void FitToMonitor(nint window)
    {
        if (MonitorOf(window) is not { } monitor) return;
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

    private nint OnWindowMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int settingChange = 0x001A;
        if (message == settingChange && lParam != 0 && Marshal.PtrToStringUni(lParam) == "ImmersiveColorSet") Look.OnWindowsChanged();
        return 0;
    }

    /// <summary>The display this window is on, or null if the agent does not know it.</summary>
    private DisplayState? CurrentDisplay()
    {
        nint window = new WindowInteropHelper(this).Handle;
        if (window == 0 || _state is not { } state) return null;
        return MonitorOf(window) is { } monitor ? state.Displays.FirstOrDefault(d => d.DeviceName == monitor.DeviceName) : null;
    }

    private static MonitorInfo? MonitorOf(nint window)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>(), DeviceName = "" };
        return GetMonitorInfo(MonitorFromWindow(window, 2), ref info) ? info : null;
    }

    private static void Show(UIElement element, bool visible) => element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    private static void Restart(DispatcherTimer timer)
    {
        timer.Stop();
        timer.Start();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public int Left, Top, Right, Bottom;
        public int WorkLeft, WorkTop, WorkRight, WorkBottom;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
    }

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint window, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern int AllowSetForegroundWindow(int processId);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
