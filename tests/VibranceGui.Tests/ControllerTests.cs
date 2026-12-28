using VibranceGui.Core;
using VibranceGui.Ipc;

namespace VibranceGui.Tests;

internal static class ControllerTests
{
    private const string D1 = @"\\.\DISPLAY1";
    private const string D2 = @"\\.\DISPLAY2";

    /// <summary>Two displays: "oled" is DISPLAY1, "office" is DISPLAY2. Level equals driver value for both.</summary>
    private sealed class Rig
    {
        public readonly ManualClock Clock = new();
        public readonly FakeBackend Backend = new();
        public readonly FakeForeground Foreground = new();
        public readonly FakeRecovery Recovery = new();
        public readonly List<string> Log = [];
        public readonly FakeBackend.Screen Oled;
        public readonly FakeBackend.Screen Office;
        public AppSettings Settings;
        public VibranceController Controller;

        public Rig(int? desktop = null, bool onlyGameDisplay = true, int oled = 50, int office = 50)
        {
            Oled = Backend.Add("oled", D1, oled);
            Office = Backend.Add("office", D2, office);
            Settings = new AppSettings
            {
                DesktopLevel = desktop,
                Profiles =
                [
                    new() { Id = "g", ExeName = "game.exe", Name = "Game", Level = 80, OnlyGameDisplay = onlyGameDisplay },
                    new() { Id = "o", ExeName = "other.exe", Level = 90 },
                    new() { Id = "x", ExeName = "off.exe", Level = 100, Enabled = false }
                ]
            };
            Controller = Create();
        }

        public VibranceController Create() => new(Backend, Foreground, Recovery, Settings, Clock, Log.Add);

        public Rig Start()
        {
            Controller.Start();
            Backend.Writes.Clear();
            Backend.Reads = 0;
            return this;
        }

        public ControllerState State => Controller.State;

        public int Advance(double milliseconds) => Clock.Advance(milliseconds, () => Controller.NextWake, Controller.Tick);

        /// <summary>Puts a window in front without waiting for the reaction.</summary>
        public void Raise(string? exe, string display = D1)
        {
            FocusSilently(exe, display);
            Controller.NotifyForegroundChanged();
        }

        public void FocusSilently(string? exe, string display = D1) => Foreground.Window = exe is null ? null : new(exe, display);

        public void Focus(string? exe, string display = D1)
        {
            Raise(exe, display);
            Settle();
        }

        public void Settle() => Advance(200);

        public void ChangeDisplays()
        {
            Controller.NotifyDisplaysChanged();
            Advance(800);
        }

        /// <summary>The process disappears without a chance to clean up. The driver and the restore file stay.</summary>
        public VibranceController CrashAndRestart()
        {
            FocusSilently("explorer.exe");
            Controller = Create();
            return Controller;
        }
    }

    [Test]
    private static void Start_writes_nothing_without_a_desktop_level()
    {
        var rig = new Rig(oled: 63, office: 50);
        rig.Oled.Hdr = true;
        rig.Controller.Start();
        Check.Equal(0, rig.Backend.Writes.Count);
        Check.Equal(null, rig.State.Game);
        Check.Equal(63, rig.State.Displays[0].Level);
        Check.Sequence([true, null], rig.State.Displays.Select(d => d.Hdr));
    }

    [Test]
    private static void A_game_gets_its_level_at_once_but_leaving_it_waits()
    {
        var rig = new Rig().Start();
        rig.Raise("game.exe");
        rig.Advance(1);
        Check.Equal(80, rig.Oled.Value);
        rig.Raise("explorer.exe");
        rig.Advance(100);
        Check.Equal(80, rig.Oled.Value);
        rig.Advance(60);
        Check.Equal(50, rig.Oled.Value);
    }

    [Test]
    private static void A_game_that_is_being_restored_does_not_light_up_the_wrong_display()
    {
        var rig = new Rig().Start();
        rig.Foreground.Window = new("game.exe", D1, InPlace: false);
        rig.Controller.NotifyForegroundChanged();
        rig.Advance(20);
        rig.FocusSilently("game.exe", D2);
        rig.Settle();
        Check.Sequence(["office=80"], rig.Backend.Writes);
    }

    [Test]
    private static void A_game_that_moves_after_its_start_is_followed()
    {
        var rig = new Rig().Start();
        rig.Focus("game.exe");
        rig.FocusSilently("game.exe", D2);
        rig.Advance(3100);
        Check.Equal((50, 80), (rig.Oled.Value, rig.Office.Value));
        Check.Equal(null, rig.Controller.NextWake);
    }

    [Test]
    private static void A_crash_before_the_second_game_level_was_written_is_repaired()
    {
        var rig = new Rig().Start();
        rig.Focus("game.exe");
        rig.Oled.RejectWrites = true;
        rig.Focus("other.exe");
        rig.Oled.RejectWrites = false;
        Check.Equal(80, rig.Oled.Value);
        rig.CrashAndRestart().Start();
        Check.Equal(50, rig.Oled.Value);
    }

    [Test]
    private static void Start_applies_a_fixed_desktop_level_to_all_displays()
    {
        var rig = new Rig(desktop: 60, oled: 70, office: 60);
        rig.Controller.Start();
        Check.Sequence(["oled=60"], rig.Backend.Writes);
    }

    [Test]
    private static void Start_recognizes_a_game_that_is_already_in_front()
    {
        var rig = new Rig();
        rig.FocusSilently("game.exe");
        rig.Controller.Start();
        Check.Sequence(["oled=80"], rig.Backend.Writes);
        Check.Equal("Game", rig.State.Game?.DisplayName);
    }

    [Test]
    private static void Game_changes_only_its_own_display()
    {
        var rig = new Rig().Start();
        rig.Focus("GAME.EXE", D2);
        Check.Sequence(["office=80"], rig.Backend.Writes);
        Check.Equal(50, rig.Oled.Value);
        Check.True(rig.State.Displays.Single(d => d.Id == "office").InGame);
    }

    [Test]
    private static void Game_changes_all_displays_if_asked_to()
    {
        var rig = new Rig(onlyGameDisplay: false).Start();
        rig.Focus("game.exe", D2);
        Check.Sequence(["oled=80", "office=80"], rig.Backend.Writes.OrderDescending());
        rig.Focus("explorer.exe");
        Check.Equal((50, 50), (rig.Oled.Value, rig.Office.Value));
    }

    [Test]
    private static void Losing_focus_restores_what_the_display_had_before()
    {
        var rig = new Rig(oled: 57).Start();
        rig.Focus("game.exe");
        rig.Focus("explorer.exe");
        Check.Sequence(["oled=80", "oled=57"], rig.Backend.Writes);
    }

    [Test]
    private static void Losing_focus_restores_a_level_below_neutral_exactly()
    {
        var rig = new Rig(oled: 20).Start();
        rig.Focus("game.exe");
        rig.Focus("explorer.exe");
        Check.Equal(20, rig.Oled.Value);
    }

    [Test]
    private static void A_change_in_the_control_panel_is_respected()
    {
        var rig = new Rig().Start();
        rig.Oled.Value = 65;
        rig.Focus("game.exe");
        rig.Focus("explorer.exe");
        Check.Equal(65, rig.Oled.Value);
    }

    [Test]
    private static void Losing_focus_goes_to_the_fixed_desktop_level()
    {
        var rig = new Rig(desktop: 55).Start();
        rig.Focus("game.exe");
        rig.Focus("explorer.exe");
        Check.Sequence(["oled=80", "oled=55"], rig.Backend.Writes);
    }

    [Test]
    private static void Switching_between_games_does_not_pass_through_the_desktop_level()
    {
        var rig = new Rig().Start();
        rig.Focus("game.exe");
        rig.Focus("other.exe");
        Check.Sequence(["oled=80", "oled=90"], rig.Backend.Writes);
        rig.Focus("explorer.exe");
        Check.Equal(50, rig.Oled.Value);
    }

    [Test]
    private static void Disabled_and_unknown_programs_count_as_desktop()
    {
        var rig = new Rig().Start();
        rig.Focus("off.exe");
        rig.Focus("notepad.exe");
        Check.Equal(0, rig.Backend.Writes.Count);
        Check.Equal(null, rig.State.Game);
    }

    [Test]
    private static void Moving_the_game_to_another_display_moves_the_level()
    {
        var rig = new Rig(office: 52).Start();
        rig.Focus("game.exe", D1);
        rig.Focus("game.exe", D2); // The watcher reports the end of a move the same way.
        Check.Equal((50, 80), (rig.Oled.Value, rig.Office.Value));
        rig.Focus("explorer.exe");
        Check.Equal((50, 52), (rig.Oled.Value, rig.Office.Value));
    }

    [Test]
    private static void Identical_events_never_touch_the_driver()
    {
        var rig = new Rig(desktop: 60).Start();
        rig.Focus("game.exe");
        rig.Backend.Writes.Clear();
        rig.Backend.Reads = 0;
        int enumerations = rig.Backend.Enumerations;
        int saves = rig.Recovery.Saves;
        for (int i = 0; i < 1000; i++)
        {
            rig.Controller.NotifyForegroundChanged();
            rig.Settle();
        }
        Check.Equal((0, 0, enumerations, saves), (rig.Backend.Writes.Count, rig.Backend.Reads, rig.Backend.Enumerations, rig.Recovery.Saves));
    }

    [Test]
    private static void Nothing_is_planned_while_nothing_happens()
    {
        var rig = new Rig(desktop: 60);
        rig.Controller.Start();
        Check.Equal(null, rig.Controller.NextWake);
        rig.Focus("game.exe");
        Check.Equal(1, rig.Advance(24 * 3600 * 1000.0)); // The last look, and then nothing for as long as the game runs.
        Check.Equal(null, rig.Controller.NextWake);
        rig.Focus("explorer.exe");
        rig.ChangeDisplays();
        rig.Controller.Preview(70, TimeSpan.FromSeconds(1));
        rig.Advance(2000);
        rig.Controller.SetPaused(true);
        rig.Controller.Update(rig.Settings);
        rig.Settle();
        Check.Equal(null, rig.Controller.NextWake);
    }

    [Test]
    private static void A_game_costs_three_wake_ups()
    {
        var rig = new Rig().Start();
        for (int i = 0; i < 5; i++) rig.Raise("game.exe");
        Check.Equal(3, rig.Advance(60_000)); // One for the level and two to see whether the window has moved.
    }

    [Test]
    private static void A_short_visit_to_another_window_is_skipped()
    {
        var rig = new Rig().Start();
        rig.Focus("game.exe");
        rig.Backend.Writes.Clear();
        rig.Raise("explorer.exe");
        rig.Advance(80);
        rig.Raise("game.exe");
        rig.Settle();
        Check.Equal(0, rig.Backend.Writes.Count);
    }

    [Test]
    private static void A_stream_of_events_does_not_delay_the_change_forever()
    {
        var rig = new Rig().Start();
        for (int i = 0; i < 10; i++)
        {
            rig.Raise("game.exe");
            rig.Advance(50);
        }
        Check.Sequence(["oled=80"], rig.Backend.Writes);
    }

    [Test]
    private static void No_foreground_window_keeps_the_current_level()
    {
        var rig = new Rig().Start();
        rig.Focus("game.exe");
        rig.Raise(null);
        // Looks again a few times and then leaves it at that. The lock screen can last for hours.
        Check.True(rig.Advance(10 * 3600 * 1000.0) <= 7);
        Check.Equal(80, rig.Oled.Value);
        Check.Equal(null, rig.Controller.NextWake);
        rig.Focus("explorer.exe");
        Check.Equal(50, rig.Oled.Value);
    }

    [Test]
    private static void A_window_that_appears_a_little_late_is_found()
    {
        var rig = new Rig().Start();
        rig.Focus(null);
        rig.FocusSilently("game.exe"); // Windows announced the change before the window was there.
        rig.Advance(500);
        Check.Equal(80, rig.Oled.Value);
    }

    [Test]
    private static void A_store_app_that_moves_into_its_frame_late_is_found()
    {
        var rig = new Rig().Start();
        rig.Foreground.Window = new("", D1, Certain: false);
        rig.Controller.NotifyForegroundChanged();
        rig.Settle();
        Check.Equal(50, rig.Oled.Value);
        rig.FocusSilently("game.exe");
        rig.Advance(500);
        Check.Equal(80, rig.Oled.Value);
    }

    [Test]
    private static void A_program_that_stays_unknown_counts_as_desktop_and_is_not_asked_about_forever()
    {
        var rig = new Rig().Start();
        rig.Focus("game.exe");
        rig.Foreground.Window = new("", D1, Certain: false);
        rig.Controller.NotifyForegroundChanged();
        Check.True(rig.Advance(3600 * 1000.0) <= 5);
        Check.Equal(50, rig.Oled.Value);
        Check.Equal(null, rig.Controller.NextWake);
    }

    [Test]
    private static void A_failing_foreground_source_keeps_the_current_level()
    {
        var rig = new Rig().Start();
        rig.Focus("game.exe");
        rig.Foreground.Error = new InvalidOperationException("no");
        rig.Advance(10_000);
        Check.Equal(80, rig.Oled.Value);
    }

    [Test]
    private static void Pause_returns_to_the_desktop_and_resume_picks_the_game_up_again()
    {
        var rig = new Rig().Start();
        rig.Focus("game.exe");
        rig.Controller.SetPaused(true);
        Check.Equal(50, rig.Oled.Value);
        Check.Equal(null, rig.State.Game);
        rig.Focus("other.exe");
        Check.Equal(50, rig.Oled.Value);
        rig.Controller.SetPaused(false);
        Check.Equal(90, rig.Oled.Value);
    }

    [Test]
    private static void Changed_settings_apply_to_the_running_game()
    {
        var rig = new Rig().Start();
        rig.Focus("game.exe");
        rig.Controller.Update(rig.Settings with { Profiles = rig.Settings.Profiles.SetItem(0, rig.Settings.Profiles[0] with { Level = 85 }) });
        rig.Settle();
        Check.Equal(85, rig.Oled.Value);
        rig.Controller.Update(rig.Settings with { Profiles = rig.Settings.Profiles.RemoveAt(0) });
        rig.Settle();
        Check.Equal(50, rig.Oled.Value);
    }

    [Test]
    private static void Dragging_a_slider_does_not_write_every_step()
    {
        var rig = new Rig(desktop: 50).Start();
        for (int level = 51; level <= 100; level++)
        {
            rig.Controller.Update(rig.Settings with { DesktopLevel = level });
            rig.Advance(4);
        }
        rig.Settle();
        Check.True(rig.Backend.Writes.Count <= 2 * 6, $"{rig.Backend.Writes.Count} writes for two displays");
        Check.Equal((100, 100), (rig.Oled.Value, rig.Office.Value));
    }

    [Test]
    private static void Dropping_the_fixed_desktop_level_brings_back_the_original_value()
    {
        var rig = new Rig(desktop: 60, oled: 53).Start();
        rig.Controller.Update(rig.Settings with { DesktopLevel = null });
        rig.Settle();
        Check.Equal(53, rig.Oled.Value);
    }

    [Test]
    private static void Stop_restores_and_goes_quiet()
    {
        var rig = new Rig().Start();
        rig.Focus("game.exe");
        rig.Controller.Stop();
        Check.Equal(50, rig.Oled.Value);
        Check.Equal(0, rig.Recovery.Entries.Length);
        Check.Equal(ControllerState.Stopped, rig.State);
        Check.Equal(null, rig.Controller.NextWake);
        int reads = rig.Foreground.Reads;
        rig.Controller.NotifyForegroundChanged();
        rig.Controller.NotifyDisplaysChanged();
        rig.Controller.Tick();
        rig.Controller.Stop();
        Check.Equal(reads, rig.Foreground.Reads);
    }

    [Test]
    private static void Stop_and_start_again_works()
    {
        var rig = new Rig().Start();
        rig.Focus("game.exe");
        rig.Controller.Stop();
        rig.Controller.Start();
        Check.Equal(80, rig.Oled.Value);
    }

    [Test]
    private static void The_restore_file_exists_only_while_a_game_level_is_active()
    {
        var rig = new Rig().Start();
        Check.Equal(0, rig.Recovery.Entries.Length);
        rig.Focus("game.exe");
        Check.Sequence([new RecoveryEntry("oled", 50, 80, FakeBackend.Range)], rig.Recovery.Entries);
        rig.Focus("explorer.exe");
        Check.Equal(0, rig.Recovery.Entries.Length);
    }

    [Test]
    private static void The_restore_file_is_written_before_the_driver_is_touched()
    {
        var rig = new Rig().Start();
        int entries = -1;
        rig.Backend.BeforeWrite = () => entries = rig.Recovery.Entries.Length;
        rig.Focus("game.exe");
        Check.Equal(1, entries);
        rig.Focus("explorer.exe");
        Check.Equal(1, entries); // Still there while the desktop level is being written.
    }

    [Test]
    private static void A_crash_during_a_game_is_repaired_at_the_next_start()
    {
        var rig = new Rig(oled: 58).Start();
        rig.Focus("game.exe");
        rig.CrashAndRestart().Start();
        Check.Equal(58, rig.Oled.Value);
        Check.Equal(0, rig.Recovery.Entries.Length);
    }

    [Test]
    private static void After_a_crash_the_game_level_is_not_mistaken_for_the_desktop_level()
    {
        var rig = new Rig(oled: 58).Start();
        rig.Focus("game.exe");
        var controller = rig.CrashAndRestart();
        rig.FocusSilently("game.exe"); // The game is still running.
        rig.Backend.Writes.Clear();
        controller.Start();
        Check.Equal(0, rig.Backend.Writes.Count);
        rig.Focus("explorer.exe");
        Check.Equal(58, rig.Oled.Value);
    }

    [Test]
    private static void A_level_that_was_changed_after_the_crash_is_left_alone()
    {
        var rig = new Rig().Start();
        rig.Focus("game.exe");
        rig.Oled.Value = 66;
        rig.CrashAndRestart().Start();
        Check.Equal(66, rig.Oled.Value);
        Check.Equal(0, rig.Recovery.Entries.Length);
    }

    [Test]
    private static void A_display_that_is_missing_after_a_crash_is_repaired_when_it_returns()
    {
        var rig = new Rig().Start();
        rig.Focus("game.exe");
        rig.Oled.Attached = false;
        rig.CrashAndRestart().Start();
        Check.Equal(1, rig.Recovery.Entries.Length);
        rig.Oled.Attached = true;
        rig.ChangeDisplays();
        Check.Equal(50, rig.Oled.Value);
        Check.Equal(0, rig.Recovery.Entries.Length);
    }

    [Test]
    private static void A_failed_repair_is_tried_again()
    {
        var rig = new Rig().Start();
        rig.Focus("game.exe");
        rig.Oled.RejectWrites = true;
        rig.CrashAndRestart().Start();
        Check.Equal(1, rig.Recovery.Entries.Length);
        rig.Oled.RejectWrites = false;
        rig.Advance(7000);
        Check.Equal(50, rig.Oled.Value);
        Check.Equal(0, rig.Recovery.Entries.Length);
    }

    [Test]
    private static void Unplugging_the_game_display_keeps_its_desktop_value_in_mind()
    {
        var rig = new Rig(oled: 54).Start();
        rig.Focus("game.exe");
        rig.Oled.Attached = false;
        rig.Office.GdiName = D1; // Windows renumbers what is left.
        rig.ChangeDisplays();
        Check.Equal(80, rig.Office.Value);
        rig.Focus("explorer.exe");
        Check.Equal(50, rig.Office.Value);
        Check.Equal("oled", rig.Recovery.Entries.Single().DisplayId);

        rig.Oled.Attached = true;
        rig.Oled.GdiName = D2;
        rig.ChangeDisplays();
        Check.Equal(54, rig.Oled.Value);
        Check.Equal(0, rig.Recovery.Entries.Length);
    }

    [Test]
    private static void An_unplugged_display_is_still_owed_a_restore_after_exit()
    {
        var rig = new Rig(oled: 54).Start();
        rig.Focus("game.exe");
        rig.Oled.Attached = false;
        rig.ChangeDisplays();
        rig.Controller.Stop();
        Check.Equal(1, rig.Recovery.Entries.Length);
        rig.Oled.Attached = true;
        rig.CrashAndRestart().Start();
        Check.Equal(54, rig.Oled.Value);
    }

    [Test]
    private static void A_level_that_a_mode_change_reset_is_set_again()
    {
        var rig = new Rig().Start();
        rig.Focus("game.exe");
        rig.Oled.Value = 50; // What some drivers do when a game switches to exclusive fullscreen.
        rig.ChangeDisplays();
        Check.Equal(80, rig.Oled.Value);
    }

    [Test]
    private static void A_display_change_on_the_desktop_does_not_undo_a_manual_change()
    {
        var rig = new Rig().Start();
        rig.Oled.Value = 70;
        rig.ChangeDisplays();
        Check.Equal(70, rig.Oled.Value);
        Check.Equal(0, rig.Backend.Writes.Count);
    }

    [Test]
    private static void Several_display_notifications_lead_to_one_enumeration()
    {
        var rig = new Rig().Start();
        int before = rig.Backend.Enumerations;
        for (int i = 0; i < 5; i++)
        {
            rig.Controller.NotifyDisplaysChanged();
            rig.Advance(100);
        }
        rig.Advance(3000);
        Check.Equal(before + 1, rig.Backend.Enumerations);
    }

    [Test]
    private static void A_new_driver_range_discards_old_numbers()
    {
        var rig = new Rig(oled: 54).Start();
        rig.Focus("game.exe");
        rig.Oled.Range = new NativeRange(0, 0, 63);
        rig.Oled.Value = 0;
        rig.ChangeDisplays();
        Check.Equal(38, rig.Oled.Value); // 80 percent on the old scale.
        rig.Focus("explorer.exe");
        Check.Equal(0, rig.Oled.Value);
    }

    [Test]
    private static void A_rejected_write_is_reported_and_retried_with_growing_pauses()
    {
        var rig = new Rig().Start();
        rig.Oled.RejectWrites = true;
        rig.Focus("game.exe");
        Check.Equal("rejected", rig.State.Displays[0].Error);
        rig.Advance(120_000);
        Check.True(rig.Backend.Writes.Count is >= 4 and <= 7, $"{rig.Backend.Writes.Count} attempts in two minutes");
        Check.Equal(1, rig.Log.Count(l => l.Contains("rejected")));
        rig.Advance(24 * 3600 * 1000.0);
        Check.True(rig.Backend.Writes.Count <= 10, $"{rig.Backend.Writes.Count} attempts in a day");
        Check.Equal(null, rig.Controller.NextWake);
        rig.Oled.RejectWrites = false;
        rig.Focus("game.exe"); // The next event is a good reason to try again.
        Check.Equal(80, rig.Oled.Value);
        Check.Equal(null, rig.State.Displays[0].Error);
    }

    [Test]
    private static void Leaving_a_game_does_not_wait_for_the_retry_pause()
    {
        var rig = new Rig().Start();
        rig.Focus("game.exe");
        rig.Oled.RejectWrites = true;
        rig.Focus("other.exe");
        rig.Oled.RejectWrites = false;
        rig.Focus("explorer.exe");
        Check.Equal(50, rig.Oled.Value);
    }

    [Test]
    private static void A_failed_restore_stays_in_the_restore_file()
    {
        var rig = new Rig().Start();
        rig.Focus("game.exe");
        rig.Oled.RejectWrites = true;
        rig.Controller.Stop();
        Check.Equal(1, rig.Recovery.Entries.Length);
        rig.Oled.RejectWrites = false;
        rig.CrashAndRestart().Start();
        Check.Equal(50, rig.Oled.Value);
    }

    [Test]
    private static void Stopping_does_not_wait_for_the_retry_pause()
    {
        var rig = new Rig().Start();
        rig.Focus("game.exe");
        rig.Oled.RejectWrites = true;
        rig.Focus("explorer.exe");
        rig.Oled.RejectWrites = false;
        rig.Controller.Stop();
        Check.Equal(50, rig.Oled.Value);
    }

    [Test]
    private static void Entering_a_game_after_a_failed_restore_keeps_the_real_desktop_value()
    {
        var rig = new Rig(oled: 56).Start();
        rig.Focus("game.exe");
        rig.Oled.RejectWrites = true;
        rig.Focus("explorer.exe");
        rig.Oled.RejectWrites = false;
        rig.Focus("other.exe");
        rig.Focus("explorer.exe");
        Check.Equal(56, rig.Oled.Value);
    }

    [Test]
    private static void One_broken_display_does_not_affect_the_other()
    {
        var rig = new Rig(onlyGameDisplay: false).Start();
        rig.Oled.RejectWrites = true;
        rig.Focus("game.exe");
        Check.Equal(80, rig.Office.Value);
    }

    [Test]
    private static void An_exception_from_the_driver_is_reported_like_a_rejection()
    {
        var rig = new Rig().Start();
        rig.Backend.WriteException = new InvalidOperationException("boom");
        rig.Focus("game.exe");
        Check.Equal("boom", rig.State.Displays[0].Error);
        rig.Backend.WriteException = null;
        rig.Focus("explorer.exe");
        Check.Equal(50, rig.Oled.Value);
    }

    [Test]
    private static void A_driver_that_is_not_ready_at_logon_is_picked_up_later()
    {
        var rig = new Rig();
        rig.FocusSilently("game.exe");
        rig.Backend.EnumerationError = new InvalidOperationException("no driver");
        rig.Controller.Start();
        Check.Equal("no driver", rig.State.Error);
        rig.Advance(3000);
        rig.Backend.EnumerationError = null;
        rig.Advance(4000);
        Check.Equal(null, rig.State.Error);
        Check.Equal(80, rig.Oled.Value);
    }

    [Test]
    private static void No_supported_display_is_reported_and_not_asked_for_constantly()
    {
        var rig = new Rig();
        rig.Backend.Screens.Clear();
        rig.Controller.Start();
        Check.True(rig.State.Error is not null);
        rig.Advance(24 * 3600 * 1000.0);
        Check.True(rig.Backend.Enumerations < 12, $"{rig.Backend.Enumerations} enumerations in a day");
        rig.Backend.Add("new", D1);
        rig.ChangeDisplays();
        Check.Equal(null, rig.State.Error);
    }

    [Test]
    private static void A_display_whose_driver_is_not_ready_after_waking_up_is_looked_at_again()
    {
        var rig = new Rig().Start();
        rig.Focus("game.exe");
        rig.Oled.Range = default;
        rig.ChangeDisplays();
        Check.True(!rig.State.Displays[0].SupportsVibrance);
        rig.Oled.Range = FakeBackend.Range;
        rig.Oled.Value = 50; // The driver starts anew.
        rig.Advance(6000);
        Check.Equal(80, rig.Oled.Value);
        rig.Office.Range = default;
        rig.ChangeDisplays();
        rig.Advance(24 * 3600 * 1000.0);
        Check.Equal(null, rig.Controller.NextWake);
    }

    [Test]
    private static void A_game_on_an_uncontrolled_display_is_reported()
    {
        var rig = new Rig().Start();
        rig.Focus("game.exe", @"\\.\DISPLAY9");
        Check.Equal("g", rig.State.Game?.Id);
        Check.True(rig.State.Displays.All(d => !d.InGame));
        Check.Equal(0, rig.Backend.Writes.Count);
    }

    [Test]
    private static void A_restore_file_that_cannot_be_written_does_not_stop_the_app()
    {
        var rig = new Rig().Start();
        rig.Recovery.SaveError = new IOException("disk full");
        rig.Focus("game.exe");
        rig.Focus("explorer.exe");
        Check.Sequence(["oled=80", "oled=50"], rig.Backend.Writes);
        Check.True(rig.Log.Any(l => l.Contains("disk full")));
    }

    [Test]
    private static void A_restore_file_that_cannot_be_read_does_not_stop_the_app()
    {
        var rig = new Rig();
        rig.Recovery.LoadError = new IOException("locked");
        rig.Start();
        rig.Focus("game.exe");
        Check.Equal(80, rig.Oled.Value);
    }

    [Test]
    private static void Displays_on_another_gpu_are_listed_but_not_touched()
    {
        var rig = new Rig(desktop: 60, onlyGameDisplay: false);
        rig.Office.Range = default;
        rig.Office.Value = 0;
        rig.Controller.Start();
        rig.Focus("game.exe", D2);
        rig.Controller.Stop();
        Check.Sequence(["oled=60", "oled=80", "oled=60"], rig.Backend.Writes);
    }

    [Test]
    private static void A_preview_ends_on_its_own()
    {
        var rig = new Rig(oled: 52).Start();
        rig.Controller.Preview(95, TimeSpan.FromSeconds(3), "oled");
        rig.Settle();
        Check.Equal((95, 50), (rig.Oled.Value, rig.Office.Value));
        Check.True(rig.State.Displays[0].InPreview);
        Check.Equal(1, rig.Recovery.Entries.Length);
        rig.Advance(3000);
        Check.Equal(52, rig.Oled.Value);
        Check.Equal(0, rig.Recovery.Entries.Length);
        Check.Equal(null, rig.Controller.NextWake);
    }

    [Test]
    private static void A_preview_can_follow_a_slider_and_be_ended_early()
    {
        var rig = new Rig().Start();
        for (int level = 60; level <= 90; level++)
        {
            rig.Controller.Preview(level, TimeSpan.FromSeconds(2));
            rig.Advance(100);
        }
        Check.Equal((90, 90), (rig.Oled.Value, rig.Office.Value));
        rig.Controller.Preview(90, TimeSpan.Zero);
        rig.Settle();
        Check.Equal((50, 50), (rig.Oled.Value, rig.Office.Value));
    }

    [Test]
    private static void A_preview_beats_the_game_and_the_pause_and_then_gives_way()
    {
        var rig = new Rig().Start();
        rig.Focus("game.exe");
        rig.Controller.Preview(65, TimeSpan.FromSeconds(1));
        rig.Settle();
        Check.Equal(65, rig.Oled.Value);
        rig.Advance(1000);
        Check.Equal(80, rig.Oled.Value);
        rig.Controller.SetPaused(true);
        rig.Controller.Preview(65, TimeSpan.FromSeconds(1));
        rig.Settle();
        Check.Equal(65, rig.Oled.Value);
        rig.Advance(1000);
        Check.Equal(50, rig.Oled.Value);
    }

    [Test]
    private static void The_end_of_a_preview_does_not_cut_the_delay_short()
    {
        var rig = new Rig().Start();
        rig.Focus("game.exe");
        rig.Controller.Preview(65, TimeSpan.FromSeconds(1));
        rig.Advance(960);
        rig.Raise("explorer.exe");
        rig.Advance(60);
        Check.Equal(80, rig.Oled.Value);
        rig.FocusSilently("game.exe");
        rig.Advance(1000);
        Check.Sequence(["oled=80", "oled=65", "office=65", "oled=80", "office=50"], rig.Backend.Writes);
    }

    [Test]
    private static void State_changes_are_announced_once()
    {
        var rig = new Rig().Start();
        var seen = new List<string?>();
        rig.Controller.StateChanged += () => seen.Add(rig.State.Game?.Id);
        for (int i = 0; i < 10; i++) rig.Focus("game.exe");
        rig.Focus("explorer.exe");
        Check.Sequence(["g", null], seen);
    }
}
