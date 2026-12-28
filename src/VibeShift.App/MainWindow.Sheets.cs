using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using VibeShift.Ipc;
using VibeShift.Windows;

namespace VibeShift.App;

/// <summary>The panel on the right: add a game, or settings.</summary>
internal sealed partial class MainWindow
{
    /// <summary>File names (without .exe) that are not games but often run, so they go to the end of the list.</summary>
    private static readonly HashSet<string> NotGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "discord", "spotify", "steam", "steamwebhelper", "epicgameslauncher",
        "riotclientux", "battle.net", "obs64", "code", "devenv", "rider64", "windowsterminal", "notepad", "taskmgr", "systemsettings", "applicationframehost",
        "nvidia app", "teams", "ms-teams", "outlook", "winword", "excel", "powerpnt", "whatsapp", "telegram", "slack", "claude", "zen", "helium",
    };

    private FrameworkElement? _openSheet;
    private UIElement? _focusBefore;
    private IReadOnlyList<RunningProgram> _running = [];
    private bool _recording;

    /// <summary>Lists the running programs. The snapshot tool replaces it.</summary>
    internal Func<IReadOnlyList<RunningProgram>> ListRunning { get; set; } = RunningPrograms.List;

    /// <summary>The snapshot tool must not touch the real one.</summary>
    internal StartMenu StartMenu { get; set; } = new();

    // ---------------------------------------------------------------- open and close

    internal void OpenSheet(FrameworkElement sheet)
    {
        if (_openSheet is null) _focusBefore = Keyboard.FocusedElement as UIElement;
        Show(AddSheet, sheet == AddSheet);
        Show(SettingsSheet, sheet == SettingsSheet);
        SheetTitle.Text = sheet == AddSheet ? "Add a game" : "Settings";
        bool slide = _openSheet is null && Drawing.MayMove;
        _openSheet = sheet;
        if (sheet == AddSheet)
        {
            LookForRunning();
            SearchBox.Text = "";
        }
        Show(SheetLayer, true);
        RefreshSheet();
        SheetOffset.BeginAnimation(TranslateTransform.XProperty, slide
            ? new DoubleAnimation(Sheet.Width + 24, 0, TimeSpan.FromMilliseconds(160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } }
            : null);
        // Only visible elements can take the focus, and this one becomes visible with the next layout.
        Dispatcher.BeginInvoke(() => (sheet == AddSheet ? (UIElement)SearchBox : SheetClose).Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void CloseSheet()
    {
        if (_openSheet is null) return;
        _openSheet = null;
        StopRecording();
        Show(SheetLayer, false);
        if (_focusBefore is { IsVisible: true } before) before.Focus();
        _focusBefore = null;
        Refresh();
    }

    private void RefreshSheet()
    {
        if (_session.State is not { } state || _openSheet is null) return;
        if (_openSheet == AddSheet) FillRunning();
        else FillSettings(state);
    }

    private void OnOpenAdd(object sender, RoutedEventArgs e) => OpenSheet(AddSheet);
    private void OnOpenSettings(object sender, RoutedEventArgs e) => OpenSheet(SettingsSheet);
    private void OnCloseSheet(object sender, RoutedEventArgs e) => CloseSheet();
    private void OnSheetOutside(object sender, MouseButtonEventArgs e) => CloseSheet();

    private void OnWindowKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _recording) return;
        if (MenuLayer.Visibility == Visibility.Visible) CloseMenu();
        else if (_openSheet is not null) CloseSheet();
        else return;
        e.Handled = true;
    }

    // ---------------------------------------------------------------- add a game

    /// <summary>Everything with a window, likely games first.</summary>
    private IReadOnlyList<RunningProgram> Running() =>
        [.. ListRunning().OrderBy(IsNoGame)];

    private static bool IsNoGame(RunningProgram program) => NotGames.Contains(Path.GetFileNameWithoutExtension(program.ExeName));

    private void OnSearch(object sender, TextChangedEventArgs e)
    {
        if (_openSheet == AddSheet) FillRunning();
    }

    private void FillRunning()
    {
        string query = SearchBox.Text.Trim();
        var hits = _running.Where(p => p.WindowTitle.Contains(query, StringComparison.CurrentCultureIgnoreCase) || p.ExeName.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        Fill(RunningList, ProgramsKey(hits), () =>
        {
            foreach (var program in hits) RunningList.Children.Add(ProgramRow(program));
            if (hits.Count == 0) RunningList.Children.Add(Hint(_running.Count == 0
                ? "No program with a window is running."
                : "No running program matches. Start the game first, or browse for its .exe file."));
        });
    }

    private void FillSuggestions()
    {
        var likely = _running.Where(p => !IsNoGame(p)).Take(2).ToList();
        Fill(Suggestions, ProgramsKey(likely), () =>
        {
            foreach (var program in likely) Suggestions.Children.Add(ProgramRow(program));
            if (likely.Count == 0) Suggestions.Children.Add(Hint("Start your game, then come back here."));
        });
    }

    /// <summary>The rows look different as soon as a program is in the list of games.</summary>
    private string ProgramsKey(List<RunningProgram> programs) => programs.Count == 0
        ? $"none of {_running.Count}"
        : string.Join('|', programs.Select(p => p.ExeName + p.WindowTitle + (Existing(p.ExeName) is not null)));

    private Profile? Existing(string exeName) => _session.State?.Profiles.FirstOrDefault(p => p.ExeName.Equals(exeName, StringComparison.OrdinalIgnoreCase));

    private DockPanel ProgramRow(RunningProgram program)
    {
        bool added = Existing(program.ExeName) is not null;
        var button = new Button { Content = added ? "Added" : "Add", IsEnabled = !added, MinWidth = 66, VerticalAlignment = VerticalAlignment.Center };
        button.SetResourceReference(StyleProperty, added ? "PillButton" : "WhiteButton");
        button.Height = 36;
        button.Click += async (_, _) => await AddAsync(program.ExeName, program.ExePath, program.WindowTitle.Trim());
        AutomationProperties.SetName(button, added ? $"{program.WindowTitle} is in your list" : $"Add {program.WindowTitle}");

        var badge = GameLook.Of(program.WindowTitle.Trim(), program.ExePath).Badge(36);
        badge.Margin = new Thickness(0, 0, 12, 0);
        var small = new TextBlock { Text = program.ExeName, Margin = new Thickness(0, 2, 0, 0) };
        small.SetResourceReference(StyleProperty, "Quiet");
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        text.Children.Add(new TextBlock { Text = program.WindowTitle, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(small);

        var row = new DockPanel { Height = 62 };
        DockPanel.SetDock(button, System.Windows.Controls.Dock.Right);
        row.Children.Add(button);
        row.Children.Add(badge);
        row.Children.Add(text);
        return row;
    }

    private async Task AddAsync(string exeName, string? exePath, string name)
    {
        _session.Flush();
        if (_session.State is not { } state) return;
        if (Existing(exeName) is null)
        {
            var added = new Profile { ExeName = exeName, ExePath = exePath, Name = name.Length <= 60 ? name : "", Level = Level.DefaultForGames };
            if (!await _session.SendAsync(l => l.SaveProfilesAsync(state.Profiles.Add(added)))) return;
        }
        CloseSheet();
        Select(Existing(exeName)?.Id);
    }

    private async void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Choose the program of a game", Filter = "Programs|*.exe", CheckFileExists = true };
        if (dialog.ShowDialog(this) == true) await AddAsync(Path.GetFileName(dialog.FileName), dialog.FileName, "");
    }

    // ---------------------------------------------------------------- settings

    private void FillSettings(AgentState state)
    {
        RefreshSwitches(state); // The entry in the Start menu may have been deleted by hand.
        if (!_recording) HotkeyButton.Content = state.PauseHotkey?.Replace("+", " + ") ?? "None";
        VersionText.Text = $"VibeShift {state.AgentVersion}";

        DisplayList.Children.Clear();
        foreach (var display in state.Displays.OrderByDescending(d => d.Primary))
        {
            string note = !display.SupportsVibrance ? "Vibrance not available"
                : display.Hdr switch { true => "HDR on", false => "HDR off", null => "Ready" };
            var below = new TextBlock { Text = display.Primary ? $"Main display. {note}" : note, Margin = new Thickness(0, 2, 0, 0) };
            below.SetResourceReference(StyleProperty, "Quiet");
            var row = new StackPanel { Margin = new Thickness(0, 6, 0, 6) };
            row.Children.Add(new TextBlock { Text = display.FriendlyName, TextTrimming = TextTrimming.CharacterEllipsis });
            row.Children.Add(below);
            DisplayList.Children.Add(row);
        }
    }

    /// <summary>The same two are in the settings and in what a new user sees first.</summary>
    private void RefreshSwitches(AgentState state)
    {
        AutostartSwitch.IsChecked = FirstAutostart.IsChecked = state.Autostart;
        StartMenuSwitch.IsChecked = FirstStartMenu.IsChecked = StartMenu.HasEntry;
    }

    private async void OnAutostart(object sender, RoutedEventArgs e) => await _session.SendAsync(l => l.SetAutostartAsync(((CheckBox)sender).IsChecked == true));

    private void OnStartMenu(object sender, RoutedEventArgs e)
    {
        try
        {
            StartMenu.Set(((CheckBox)sender).IsChecked == true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowMessage($"The Start menu could not be changed. {ex.Message}");
        }
        Refresh();
    }

    private void OnHotkey(object sender, RoutedEventArgs e)
    {
        _recording = true;
        HotkeyButton.Content = "Press the keys";
    }

    private async void OnHotkeyKey(object sender, KeyEventArgs e)
    {
        if (!_recording) return;
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        StopRecording();
        if (key is Key.Escape or Key.Tab) return;
        string? hotkey = key is Key.Delete or Key.Back ? null : Describe(Keyboard.Modifiers, key);
        await _session.SendAsync(l => l.SetPauseHotkeyAsync(hotkey));
    }

    private void OnHotkeyLeft(object sender, KeyboardFocusChangedEventArgs e) => StopRecording();

    private void StopRecording()
    {
        if (!_recording) return;
        _recording = false;
        RefreshSheet();
    }

    private static string Describe(ModifierKeys modifiers, Key key)
    {
        var parts = new List<string>();
        if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(key is >= Key.D0 and <= Key.D9 ? ((char)('0' + (key - Key.D0))).ToString()
            : key == Key.PageDown ? "PageDown" // Its other name is Next, and that is the one ToString chooses.
            : key.ToString());
        return string.Join("+", parts);
    }

    // ---------------------------------------------------------------- building blocks

    /// <summary>
    /// Fills a list again, but only if its content really changed. The agent reports often while a level moves, and a
    /// list that is rebuilt under the mouse or the keyboard focus is annoying.
    /// </summary>
    internal static void Fill(Panel list, string key, Action add)
    {
        if (key.Equals(list.Tag)) return;
        int focused = -1;
        for (int i = 0; i < list.Children.Count; i++)
        {
            if (list.Children[i].IsKeyboardFocusWithin) focused = i;
        }
        list.Tag = key;
        list.Children.Clear();
        add();
        if (focused < 0 || list.Children.Count == 0) return;
        var next = list.Children[Math.Min(focused, list.Children.Count - 1)];
        list.UpdateLayout();
        if (!next.Focus()) next.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
    }

    private static TextBlock Hint(string text)
    {
        var hint = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, LineHeight = 22, Margin = new Thickness(0, 12, 0, 0) };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Mute");
        return hint;
    }

}
