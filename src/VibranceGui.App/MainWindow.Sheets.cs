using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using VibranceGui.Ipc;
using VibranceGui.Windows;

namespace VibranceGui.App;

/// <summary>The panel on the right: add a game, all games, settings.</summary>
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
    private bool _suggested;
    private bool _recording;
    private long _removedAt = -1000;

    /// <summary>Lists the running programs. The snapshot tool replaces it.</summary>
    internal Func<IReadOnlyList<RunningProgram>> ListRunning { get; set; } = RunningPrograms.List;

    // ---------------------------------------------------------------- open and close

    internal void OpenSheet(FrameworkElement sheet)
    {
        if (_openSheet is null) _focusBefore = Keyboard.FocusedElement as UIElement;
        Show(AddSheet, sheet == AddSheet);
        Show(GamesSheet, sheet == GamesSheet);
        Show(SettingsSheet, sheet == SettingsSheet);
        SheetTitle.Text = sheet == AddSheet ? "Add a game" : sheet == GamesSheet ? "Your games" : "Settings";
        bool slide = _openSheet is null && SystemParameters.ClientAreaAnimation;
        _openSheet = sheet;
        if (sheet == AddSheet)
        {
            _running = Running();
            SearchBox.Text = "";
        }
        Show(SheetLayer, true);
        RefreshSheet();
        SheetOffset.BeginAnimation(TranslateTransform.XProperty, slide
            ? new DoubleAnimation(Sheet.Width, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } }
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
        if (_state is not { } state || _openSheet is null) return;
        if (_openSheet == AddSheet) FillRunning();
        else if (_openSheet == GamesSheet) FillGames(state);
        else FillSettings(state);
    }

    private void OnOpenAdd(object sender, RoutedEventArgs e) => OpenSheet(AddSheet);
    private void OnOpenSettings(object sender, RoutedEventArgs e) => OpenSheet(SettingsSheet);
    private void OnCloseSheet(object sender, RoutedEventArgs e) => CloseSheet();
    private void OnSheetOutside(object sender, MouseButtonEventArgs e) => CloseSheet();

    private void OnWindowKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _recording || _openSheet is null) return;
        CloseSheet();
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
        if (!_suggested)
        {
            _suggested = true;
            _running = Running();
        }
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
        : string.Join('|', programs.Select(p => p.ExeName + p.WindowTitle + _state?.Profiles.Any(g => g.ExeName.Equals(p.ExeName, StringComparison.OrdinalIgnoreCase))));

    private Border ProgramRow(RunningProgram program)
    {
        var existing = _state?.Profiles.FirstOrDefault(p => p.ExeName.Equals(program.ExeName, StringComparison.OrdinalIgnoreCase));
        var button = existing is null
            ? TextButton("Add", "InkButton", async () => await AddAsync(program.ExeName, program.ExePath, program.WindowTitle.Trim()))
            : TextButton("Added", "PlainButton", null);
        button.IsEnabled = existing is null;
        button.MinWidth = 78;
        AutomationProperties.SetName(button, existing is null ? $"Add {program.WindowTitle}" : $"{program.WindowTitle} is in your list");
        return Row(program.WindowTitle, program.ExeName, 64, button);
    }

    private async Task AddAsync(string exeName, string? exePath, string name)
    {
        FlushLevel();
        if (_state is not { } state) return;
        var existing = state.Profiles.FirstOrDefault(p => p.ExeName.Equals(exeName, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            var added = new Profile { ExeName = exeName, ExePath = exePath, Name = name.Length <= 60 ? name : "", Level = Level.DefaultForGames };
            if (!await SendAsync(l => l.SaveProfilesAsync(state.Profiles.Add(added)))) return;
            existing = _state?.Profiles.FirstOrDefault(p => p.ExeName.Equals(exeName, StringComparison.OrdinalIgnoreCase));
        }
        _selected = existing?.Id;
        CloseSheet();
        Refresh();
    }

    private async void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Choose the program of a game", Filter = "Programs|*.exe", CheckFileExists = true };
        if (dialog.ShowDialog(this) == true) await AddAsync(Path.GetFileName(dialog.FileName), dialog.FileName, "");
    }

    // ---------------------------------------------------------------- all games

    private void FillGames(AgentState state)
    {
        Fill(GamesList, string.Join('|', state.Profiles.Select(p => $"{p.Id}{p.DisplayName}{p.Level}")), () =>
        {
            foreach (var profile in state.Profiles) GamesList.Children.Add(GameRow(profile));
        });
    }

    private Border GameRow(Profile profile)
    {
        var remove = TextButton("Remove", "PlainButton", async () => await RemoveAsync(profile.Id));
        remove.Margin = new Thickness(6, 0, -14, 0);
        AutomationProperties.SetName(remove, $"Remove {profile.DisplayName}");
        var level = new TextBlock { Text = $"{profile.Level}%", VerticalAlignment = VerticalAlignment.Center };
        level.SetResourceReference(TextBlock.ForegroundProperty, "Mute");
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(level);
        right.Children.Add(remove);
        return Row(profile.DisplayName, profile.ExeName, 60, right, () =>
        {
            Select(profile.Id);
            CloseSheet();
        });
    }

    /// <summary>For the snapshot tool.</summary>
    internal void RemoveForTest(string profileId) => _ = RemoveAsync(profileId);

    private async Task RemoveAsync(string profileId)
    {
        // The next row moves up under the mouse at once. A double click must not remove that one too.
        long now = Environment.TickCount64;
        bool tooFast = now - _removedAt < 500;
        _removedAt = now;
        if (tooFast) return;
        FlushLevel();
        if (_state is not { } state) return;
        int place = state.Profiles.ToList().FindIndex(p => p.Id == profileId);
        if (place < 0) return;
        var removed = state.Profiles[place];
        if (!await SendAsync(l => l.SaveProfilesAsync(state.Profiles.RemoveAt(place)))) return;
        if (_state.Profiles.IsEmpty) CloseSheet();
        ShowMessage($"{removed.DisplayName} was removed.", "Undo", async () =>
        {
            FlushLevel();
            if (_state is not { } current) return;
            await SendAsync(l => l.SaveProfilesAsync(current.Profiles.Insert(Math.Min(place, current.Profiles.Length), removed)));
        });
    }

    // ---------------------------------------------------------------- settings

    private void FillSettings(AgentState state)
    {
        AutostartSwitch.IsChecked = state.Autostart;
        LookSystem.IsChecked = Look.Choice == LookChoice.System;
        LookLight.IsChecked = Look.Choice == LookChoice.Light;
        LookDark.IsChecked = Look.Choice == LookChoice.Dark;
        if (!_recording) HotkeyButton.Content = state.PauseHotkey?.Replace("+", " + ") ?? "None";
        VersionText.Text = $"Version {state.AgentVersion}";

        DisplayList.Children.Clear();
        foreach (var display in state.Displays)
        {
            string note = !display.SupportsVibrance ? "not connected to an NVIDIA card"
                : display.Hdr switch { true => "HDR on, vibrance may have no effect", false => "HDR off", null => "ready" };
            var right = new TextBlock { Text = display.Primary ? $"main display, {note}" : note, VerticalAlignment = VerticalAlignment.Center };
            right.SetResourceReference(TextBlock.ForegroundProperty, "Mute");
            var row = new DockPanel { Height = 36 };
            DockPanel.SetDock(right, Dock.Right);
            row.Children.Add(right);
            row.Children.Add(new TextBlock { Text = display.FriendlyName, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            DisplayList.Children.Add(row);
        }
    }

    private async void OnAutostart(object sender, RoutedEventArgs e) => await SendAsync(l => l.SetAutostartAsync(AutostartSwitch.IsChecked == true));

    private void OnLook(object sender, RoutedEventArgs e) =>
        Look.Set(sender == LookLight ? LookChoice.Light : sender == LookDark ? LookChoice.Dark : LookChoice.System);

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
        await SendAsync(l => l.SetPauseHotkeyAsync(hotkey));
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
    private static void Fill(Panel list, string key, Action add)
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

    private static Button TextButton(string text, string style, Action? click)
    {
        var button = new Button { Content = text };
        button.SetResourceReference(StyleProperty, style);
        if (click is not null) button.Click += (_, _) => click();
        return button;
    }

    /// <summary>Two lines of text, something on the right and a thin line below.</summary>
    private static Border Row(string title, string detail, double height, FrameworkElement right, Action? open = null)
    {
        var small = new TextBlock { Text = detail };
        small.SetResourceReference(StyleProperty, "Quiet");
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 0, 2) });
        text.Children.Add(small);

        FrameworkElement left = text;
        if (open is not null)
        {
            var button = TextButton("", "PlainButton", open);
            button.Content = text;
            button.Height = height - 8;
            button.Margin = new Thickness(-14, 0, 8, 0);
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            AutomationProperties.SetName(button, title);
            left = button;
        }

        right.VerticalAlignment = VerticalAlignment.Center;
        var content = new DockPanel();
        DockPanel.SetDock(right, Dock.Right);
        content.Children.Add(right);
        content.Children.Add(left);
        var row = new Border { Height = height, BorderThickness = new Thickness(0, 0, 0, 1), Child = content };
        row.SetResourceReference(Border.BorderBrushProperty, "Line");
        return row;
    }
}
