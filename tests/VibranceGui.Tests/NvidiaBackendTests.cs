using VibranceGui.Core;
using VibranceGui.Ipc;
using VibranceGui.Windows;

namespace VibranceGui.Tests;

/// <summary>
/// An NVIDIA driver and the Windows display list, both controlled by the test. Monitors keep their level wherever they
/// are plugged in. Windows names and handles are given out anew with every change, as in reality.
/// </summary>
internal sealed class FakeDriver
{
    public sealed class Monitor
    {
        public required string Id;
        public required string GdiName;
        public nint Handle;
        public int Level = 50;
        public bool Attached = true;
        public bool Named = true;
        public int ExtendedStatus;
    }

    public readonly List<Monitor> Monitors = [];
    public bool QueryRefused;
    public int Loads;
    public int Open;

    /// <summary>A driver that was restarted answers old sessions with an empty list.</summary>
    public int Generation;

    private nint _lastHandle = 100;

    public Monitor Add(string id, string gdiName, int level = 50)
    {
        var monitor = new Monitor { Id = id, GdiName = gdiName, Level = level, Handle = ++_lastHandle };
        Monitors.Add(monitor);
        return monitor;
    }

    /// <summary>Windows renumbered the displays, and all handles from before are invalid.</summary>
    public void Renumber(params (Monitor Monitor, string GdiName)[] names)
    {
        foreach (var (monitor, gdiName) in names) monitor.GdiName = gdiName;
        foreach (var monitor in Monitors) monitor.Handle = ++_lastHandle;
    }

    public NvidiaBackend CreateBackend() => new(() => new Session(this), QueryMonitors);

    private Dictionary<string, MonitorDescription> QueryMonitors() =>
        QueryRefused ? [] : Monitors.Where(m => m.Attached).ToDictionary(m => m.GdiName, m => new MonitorDescription(m.Named ? m.Id : "", m.Id, false, false));

    private sealed class Session : INvApi
    {
        private const int InvalidHandle = -8;
        private readonly FakeDriver _driver;
        private readonly int _generation;

        public Session(FakeDriver driver)
        {
            _driver = driver;
            _generation = driver.Generation;
            driver.Loads++;
            driver.Open++;
        }

        public bool HasExtended => true;
        public bool HasClassic => true;

        private IEnumerable<Monitor> Active => _generation == _driver.Generation ? _driver.Monitors.Where(m => m.Attached) : [];
        private Monitor? Find(nint handle) => Active.FirstOrDefault(m => m.Handle == handle);

        public List<(nint Handle, string GdiName)> ListDisplays() => [.. Active.Select(m => (m.Handle, m.GdiName))];

        public bool TryGetHandle(string gdiName, out nint handle)
        {
            var monitor = Active.FirstOrDefault(m => m.GdiName == gdiName);
            handle = monitor?.Handle ?? 0;
            return monitor is not null;
        }

        public int GetExtended(nint display, out DvcInfoEx info)
        {
            var monitor = Find(display);
            info = new() { Min = 0, Neutral = 50, Max = 100, Current = monitor?.Level ?? 0 };
            return monitor?.ExtendedStatus ?? InvalidHandle;
        }

        public int SetExtended(nint display, DvcInfoEx info)
        {
            var monitor = Find(display);
            if (monitor is { ExtendedStatus: 0 }) monitor.Level = info.Current;
            return monitor?.ExtendedStatus ?? InvalidHandle;
        }

        // The same setting on the old scale.
        public int GetClassic(nint display, out DvcInfo info)
        {
            var monitor = Find(display);
            info = new() { Min = 0, Max = 63, Current = monitor is null ? 0 : (int)Math.Round((monitor.Level - 50) * 63 / 50.0) };
            return monitor is null ? InvalidHandle : 0;
        }

        public int SetClassic(nint display, int level)
        {
            var monitor = Find(display);
            if (monitor is not null) monitor.Level = 50 + (int)Math.Round(level * 50 / 63.0);
            return monitor is null ? InvalidHandle : 0;
        }

        public string Describe(int status) => $"NVAPI_TEST ({status})";
        public void Dispose() => _driver.Open--;
    }
}

internal static class NvidiaBackendTests
{
    private const string D1 = @"\\.\DISPLAY1";
    private const string D2 = @"\\.\DISPLAY2";

    private sealed class Rig
    {
        public readonly ManualClock Clock = new();
        public readonly FakeDriver Driver = new();
        public readonly FakeForeground Foreground = new();
        public readonly FakeRecovery Recovery = new();
        public readonly NvidiaBackend Backend;
        public readonly VibranceController Controller;

        public Rig()
        {
            Backend = Driver.CreateBackend();
            Controller = new VibranceController(Backend, Foreground, Recovery,
                new AppSettings { Profiles = [new() { Id = "g", ExeName = "game.exe", Level = 80 }] }, Clock);
        }

        public void Advance(double milliseconds) => Clock.Advance(milliseconds, () => Controller.NextWake, Controller.Tick);

        public void Focus(string exe, string display = D1, double wait = 200)
        {
            Foreground.Window = new(exe, display);
            Controller.NotifyForegroundChanged();
            Advance(wait);
        }
    }

    [Test]
    private static void The_level_from_before_the_game_survives_a_refused_display_query()
    {
        var rig = new Rig();
        var oled = rig.Driver.Add("oled", D1, 57);
        rig.Controller.Start();
        rig.Focus("game.exe");
        rig.Driver.QueryRefused = true; // The sign-in screen is on, and the monitor wakes up.
        rig.Controller.NotifyDisplaysChanged();
        rig.Advance(1000);
        Check.True(rig.Controller.State.Error?.EndsWith('.') == true);
        rig.Driver.QueryRefused = false;
        rig.Focus("explorer.exe");
        Check.Equal(57, oled.Level);
        Check.Equal(null, rig.Controller.State.Error);
        Check.Equal(0, rig.Recovery.Entries.Length);
    }

    [Test]
    private static void After_a_long_time_on_the_sign_in_screen_the_first_window_is_enough()
    {
        var rig = new Rig();
        var oled = rig.Driver.Add("oled", D1, 57);
        rig.Controller.Start();
        rig.Focus("game.exe");
        rig.Driver.QueryRefused = true;
        rig.Controller.NotifyDisplaysChanged();
        rig.Advance(10 * 3600 * 1000.0);
        Check.Equal(null, rig.Controller.NextWake); // It has given up by now.
        rig.Driver.QueryRefused = false;
        rig.Focus("explorer.exe");
        Check.Equal(57, oled.Level);
    }

    [Test]
    private static void A_display_without_a_name_is_not_mistaken_for_a_new_one()
    {
        var rig = new Rig();
        var oled = rig.Driver.Add("oled", D1, 57);
        var office = rig.Driver.Add("office", D2, 60);
        rig.Controller.Start();
        rig.Focus("game.exe");
        oled.Named = false;
        rig.Controller.NotifyDisplaysChanged();
        rig.Advance(1000);
        Check.Equal(1, rig.Controller.State.Displays.Count(d => d.SupportsVibrance));
        rig.Focus("game.exe", D2); // The other one keeps working in the meantime.
        Check.Equal(80, office.Level);
        oled.Named = true;
        rig.Focus("explorer.exe");
        Check.Equal((57, 60), (oled.Level, office.Level));
        Check.Equal(0, rig.Recovery.Entries.Length);
    }

    [Test]
    private static void A_level_never_ends_up_on_the_monitor_that_took_over_the_name()
    {
        var rig = new Rig();
        var oled = rig.Driver.Add("oled", D1, 57);
        var office = rig.Driver.Add("office", D2, 60);
        rig.Controller.Start();
        rig.Focus("game.exe");
        Check.Equal(80, oled.Level);
        // The cable is pulled, Windows renumbers, and the focus changes before Windows has announced the new displays.
        oled.Attached = false;
        rig.Driver.Renumber((office, D1));
        rig.Focus("explorer.exe");
        Check.Equal(60, office.Level);
        Check.Equal("oled", rig.Recovery.Entries.Single().DisplayId);
        rig.Controller.NotifyDisplaysChanged();
        rig.Advance(1000);
        rig.Focus("game.exe");
        rig.Focus("explorer.exe");
        Check.Equal(60, office.Level);

        oled.Attached = true;
        rig.Driver.Renumber((oled, D1), (office, D2));
        rig.Controller.NotifyDisplaysChanged();
        rig.Advance(1000);
        Check.Equal((57, 60), (oled.Level, office.Level));
        Check.Equal(0, rig.Recovery.Entries.Length);
    }

    [Test]
    private static void A_monitor_is_followed_to_its_new_name()
    {
        var driver = new FakeDriver();
        var oled = driver.Add("oled", D1);
        var office = driver.Add("office", D2);
        using var backend = driver.CreateBackend();
        backend.GetDisplays();
        driver.Renumber((oled, D2), (office, D1));
        Check.True(backend.TryWrite("oled", 70, out _));
        Check.Equal((70, 50), (oled.Level, office.Level));
        Check.True(backend.TryRead("office", out int value));
        Check.Equal(50, value);
    }

    [Test]
    private static void Without_the_display_list_a_level_can_still_be_restored()
    {
        // Shutting down from the lock screen. The handle is still good, only Windows does not say anything.
        var driver = new FakeDriver();
        var oled = driver.Add("oled", D1);
        using var backend = driver.CreateBackend();
        backend.GetDisplays();
        driver.QueryRefused = true;
        Check.True(backend.TryWrite("oled", 70, out _));
        driver.Renumber();
        Check.True(!backend.TryWrite("oled", 60, out string? error)); // Now nobody knows which monitor this is.
        Check.True(error?.EndsWith('.') == true);
        Check.Equal(70, oled.Level);
    }

    [Test]
    private static void One_failure_does_not_change_the_scale()
    {
        var rig = new Rig();
        var oled = rig.Driver.Add("oled", D1, 57);
        rig.Controller.Start();
        rig.Focus("game.exe");
        oled.ExtendedStatus = -1;
        rig.Controller.NotifyDisplaysChanged();
        rig.Advance(1000);
        oled.ExtendedStatus = 0;
        rig.Focus("explorer.exe", wait: 10_000);
        Check.Equal(57, oled.Level);
        Check.Equal(0, rig.Recovery.Entries.Length);
    }

    [Test]
    private static void An_old_driver_is_used_with_its_own_scale()
    {
        var rig = new Rig();
        var oled = rig.Driver.Add("oled", D1, 50);
        oled.ExtendedStatus = -3;
        rig.Controller.Start();
        rig.Focus("game.exe");
        Check.Equal(80, oled.Level);
        rig.Focus("explorer.exe");
        Check.Equal(50, oled.Level);
    }

    [Test]
    private static void A_restarted_driver_gets_a_new_session()
    {
        var rig = new Rig();
        var oled = rig.Driver.Add("oled", D1, 57);
        rig.Controller.Start();
        rig.Focus("game.exe");
        rig.Driver.Generation++;
        rig.Controller.NotifyDisplaysChanged();
        rig.Advance(10_000);
        Check.Equal(null, rig.Controller.State.Error);
        rig.Focus("explorer.exe");
        Check.Equal(57, oled.Level);
        Check.Equal((2, 1), (rig.Driver.Loads, rig.Driver.Open));
        rig.Controller.Stop();
        rig.Backend.Dispose();
        Check.Equal(0, rig.Driver.Open);
    }

    [Test]
    private static void What_the_driver_says_is_wrapped_in_a_sentence()
    {
        var driver = new FakeDriver();
        var oled = driver.Add("oled", D1);
        using var backend = driver.CreateBackend();
        backend.GetDisplays();
        oled.ExtendedStatus = -5;
        Check.True(!backend.TryWrite("oled", 70, out string? error));
        Check.Equal("The NVIDIA driver refused the level: NVAPI_TEST (-5).", error);
    }
}
