using VibeShift.Core;
using VibeShift.Ipc;

namespace VibeShift.Tests;

internal static class StorageTests
{
    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("vibeshift-test-").FullName;
        public string File(string name) => System.IO.Path.Combine(Path, name);
        public string[] Files => [.. Directory.GetFiles(Path).Select(f => System.IO.Path.GetFileName(f)!).Order(StringComparer.Ordinal)];
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    private static readonly AppSettings Sample = new()
    {
        DesktopLevel = 55,
        PauseHotkey = "Ctrl+Alt+V",
        Profiles = [new() { Id = "a", ExeName = "Game.exe", Name = "Übung", ExePath = @"C:\Games\Game.exe", Level = 80, OnlyGameDisplay = false, Enabled = false }]
    };

    private static void Same(AppSettings expected, AppSettings actual) => Check.True(expected.SameAs(actual), $"{actual}");

    [Test]
    private static void Settings_from_before_the_new_name_are_taken_over()
    {
        using var old = new TempDir();
        using var dir = new TempDir();
        var settings = new AppSettings { DesktopLevel = 55, PauseHotkey = "Ctrl+Alt+V", Profiles = [new() { ExeName = "game.exe", Level = 80 }] };
        new SettingsStore(old.Path).Save(settings);
        File.WriteAllText(old.File("vibranceGUI.ini"), "[Settings]\ninactiveValue=63\n"); // Older than the other file, so it does not count.
        string before = File.ReadAllText(old.File("settings.json"));
        var result = new SettingsStore(dir.Path, oldDirectory: old.Path).Load();
        Check.Equal(LoadOutcome.Renamed, result.Outcome);
        Check.Equal((55, "Ctrl+Alt+V", "game.exe", 80), (result.Settings.DesktopLevel, result.Settings.PauseHotkey, result.Settings.Profiles[0].ExeName, result.Settings.Profiles[0].Level));
        Check.Equal(before, File.ReadAllText(old.File("settings.json")));
    }

    [Test]
    private static void Settings_survive_a_round_trip()
    {
        using var dir = new TempDir();
        var store = new SettingsStore(dir.File("new folder"));
        store.Save(Sample);
        var result = store.Load();
        Check.Equal(LoadOutcome.Loaded, result.Outcome);
        Same(Sample, result.Settings);
    }

    [Test]
    private static void An_empty_folder_is_a_first_run()
    {
        using var dir = new TempDir();
        var result = new SettingsStore(dir.Path).Load();
        Check.Equal(LoadOutcome.FirstRun, result.Outcome);
        Check.Equal(null, result.Settings.DesktopLevel);
        Check.Equal(0, dir.Files.Length);
    }

    [Test]
    private static void Saving_keeps_the_previous_version_and_no_temporary_file()
    {
        using var dir = new TempDir();
        var store = new SettingsStore(dir.Path);
        store.Save(Sample);
        store.Save(Sample with { DesktopLevel = 70 });
        Check.Sequence(["settings.json", "settings.json.bak"], dir.Files);
        Check.Equal(70, store.Load().Settings.DesktopLevel);
        File.Delete(store.FilePath);
        var result = store.Load();
        Check.Equal(LoadOutcome.RestoredFromBackup, result.Outcome);
        Check.Equal(55, result.Settings.DesktopLevel);
    }

    [Test]
    private static void A_damaged_file_is_set_aside_and_the_backup_used()
    {
        using var dir = new TempDir();
        var store = new SettingsStore(dir.Path, new ManualClock());
        store.Save(Sample);
        store.Save(Sample);
        File.WriteAllText(store.FilePath, "{ \"profiles\": [");
        var result = store.Load();
        Check.Equal(LoadOutcome.RestoredFromBackup, result.Outcome);
        Same(Sample, result.Settings);
        Check.Equal("{ \"profiles\": [", File.ReadAllText(result.CorruptFile!));
        Check.Sequence(["settings.corrupt-20260101-000000.json", "settings.json.bak"], dir.Files);
    }

    [Test]
    private static void Two_damaged_files_in_the_same_second_are_both_kept()
    {
        using var dir = new TempDir();
        var store = new SettingsStore(dir.Path, new ManualClock());
        foreach (string text in new[] { "one", "two" })
        {
            File.WriteAllText(store.FilePath, text);
            Check.Equal(LoadOutcome.Reset, store.Load().Outcome);
        }
        Check.Equal("two", File.ReadAllText(dir.File("settings.corrupt-20260101-000000-2.json")));
    }

    [Test]
    private static void Damaged_settings_do_not_bring_back_the_legacy_import()
    {
        using var dir = new TempDir();
        WriteLegacy(dir, desktop: "10", ("Game", @"C:\Game.exe", "63"));
        var store = new SettingsStore(dir.Path);
        File.WriteAllText(store.FilePath, "null");
        Check.Equal(LoadOutcome.Reset, store.Load().Outcome);
    }

    [Test]
    private static void A_locked_file_is_an_error_and_not_treated_as_damaged()
    {
        Check.NeedsWindows(); // Other systems do not enforce the lock.
        using var dir = new TempDir();
        var store = new SettingsStore(dir.Path);
        store.Save(Sample);
        using (new FileStream(store.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            try
            {
                store.Load();
                throw new CheckFailed("Load should have thrown");
            }
            catch (IOException) { }
        }
        Same(Sample, store.Load().Settings);
    }

    [Test]
    private static void Odd_values_are_brought_into_range()
    {
        using var dir = new TempDir();
        var store = new SettingsStore(dir.Path);
        File.WriteAllText(store.FilePath, """
            {
              "version": 99, "desktopLevel": 5, "future": true,
              "profiles": [
                { "id": "1", "exeName": "a.exe", "level": 400, "name": null },
                { "id": "2", "exeName": "A.EXE", "level": 60 },
                { "id": "1", "exeName": "b.exe" },
                { "exeName": " " },
                null
              ]
            }
            """);
        var settings = store.Load().Settings;
        Check.Equal(50, settings.DesktopLevel);
        Check.Sequence(["a 100", "b 75"], settings.Profiles.Select(p => $"{p.DisplayName} {p.Level}"));
        Check.Equal(2, settings.Profiles.Select(p => p.Id).Distinct().Count());
    }

    private static void WriteLegacy(TempDir dir, string? desktop, params (string Name, string File, string Level)[] games)
    {
        if (desktop is not null) File.WriteAllText(dir.File("vibranceGUI.ini"), $"[Settings]\r\ninactiveValue={desktop}\r\naffectPrimaryMonitorOnly=True\r\n");
        // Same shape as XmlSerializer writes for List<ApplicationSetting>.
        File.WriteAllText(dir.File("applicationData.xml"),
            "<?xml version=\"1.0\" encoding=\"utf-8\"?><ArrayOfApplicationSetting xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\">"
            + string.Concat(games.Select(g => $"<ApplicationSetting><Name>{g.Name}</Name><FileName>{g.File}</FileName><IngameLevel>{g.Level}</IngameLevel><IsResolutionChangeNeeded>false</IsResolutionChangeNeeded><ResolutionSettings xsi:nil=\"true\" /></ApplicationSetting>"))
            + "</ArrayOfApplicationSetting>");
    }

    [Test]
    private static void Old_settings_are_imported_and_left_untouched()
    {
        using var dir = new TempDir();
        WriteLegacy(dir, "13", ("VALORANT-Win64-Shipping", @"C:\Riot\VALORANT-Win64-Shipping.exe", "63"), ("cs2 &amp; &lt;friends&gt;", @"D:\Tom &amp; Jerry\cs2.exe", "0"), ("broken", "", "5"));
        var result = new SettingsStore(dir.Path).Load();
        Check.Equal(LoadOutcome.ImportedLegacy, result.Outcome);
        Check.Equal(60, result.Settings.DesktopLevel);
        Check.Sequence(["VALORANT-Win64-Shipping.exe 100", "cs2.exe 50"], result.Settings.Profiles.Select(g => $"{g.ExeName} {g.Level}"));
        Check.Equal(("cs2 & <friends>", @"D:\Tom & Jerry\cs2.exe"), (result.Settings.Profiles[1].Name, result.Settings.Profiles[1].ExePath));
        Check.Sequence(["applicationData.xml", "vibranceGUI.ini"], dir.Files);
    }

    [Test]
    private static void Old_amd_levels_are_not_mistaken_for_nvidia_levels()
    {
        using var dir = new TempDir();
        WriteLegacy(dir, "100", ("game", @"C:\game.exe", "50"));
        var settings = LegacyImporter.TryImport(dir.Path)!;
        Check.Equal(null, settings.DesktopLevel);
        Check.Equal(Level.DefaultForGames, settings.Profiles.Single().Level);
    }

    [Test]
    private static void A_damaged_old_game_list_still_gives_the_desktop_level()
    {
        using var dir = new TempDir();
        WriteLegacy(dir, "63");
        File.WriteAllText(dir.File("applicationData.xml"), "<ArrayOfApplicationSetting><Appl");
        var settings = LegacyImporter.TryImport(dir.Path)!;
        Check.Equal(100, settings.DesktopLevel);
        Check.Equal(0, settings.Profiles.Length);
    }

    [Test]
    private static void The_restore_file_survives_a_round_trip_and_disappears_when_empty()
    {
        using var dir = new TempDir();
        var store = new RecoveryStore(dir.File("sub"));
        store.Save([]);
        Check.Equal(0, store.Load().Length);
        var entry = new RecoveryEntry("oled", 50, 80, new NativeRange(0, 50, 100));
        store.Save([entry]);
        Check.Sequence([entry], store.Load());
        store.Save([]);
        Check.True(!File.Exists(store.FilePath));
    }

    [Test]
    private static void A_damaged_restore_file_is_ignored()
    {
        using var dir = new TempDir();
        var store = new RecoveryStore(dir.Path);
        foreach (string text in new[] { "", "{}", "null", "{\"displays\":[null]}", "garbage" })
        {
            File.WriteAllText(store.FilePath, text);
            Check.Equal(0, store.Load().Length, $"entries for '{text}'");
        }
    }
}

internal static class LevelTests
{
    [Test]
    private static void Percent_matches_the_control_panel_scale()
    {
        var modern = new NativeRange(0, 50, 100);
        var classic = new NativeRange(0, 0, 63);
        Check.Sequence([50, 75, 100], new[] { 50, 75, 100 }.Select(p => modern.FromLevel(p)));
        Check.Sequence([0, 32, 63], new[] { 50, 75, 100 }.Select(p => classic.FromLevel(p)));
        Check.Sequence([0, 63], new[] { -5, 500 }.Select(p => classic.FromLevel(p)));
    }

    [Test]
    private static void Every_percent_survives_the_way_through_the_driver()
    {
        foreach (var range in new[] { new NativeRange(0, 50, 100), new NativeRange(0, 0, 63) })
            for (int percent = 50; percent <= 100; percent++)
                Check.Equal(percent, range.ToLevel(range.FromLevel(percent)));
    }

    [Test]
    private static void A_useless_range_does_not_divide_by_zero()
    {
        Check.True(!default(NativeRange).IsUsable);
        Check.Equal(50, default(NativeRange).ToLevel(10));
    }
}
