using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using VibranceGui.Core;
using VibranceGui.Ipc;

namespace VibranceGui.Tests;

/// <summary>An agent with fakes instead of Windows, and a client that speaks raw lines.</summary>
internal sealed class AgentRig : IDisposable
{
    public readonly string Folder = Directory.CreateTempSubdirectory("vibrancegui-test-").FullName;
    public readonly ManualClock Clock = new();
    public readonly FakeBackend Backend = new();
    public readonly FakeForeground Foreground = new();
    public readonly FakeAutostart Autostart = new();
    public readonly FakeHotkey Hotkey = new();
    public readonly List<string> Log = [];
    public readonly SettingsStore Store;
    public readonly AgentCore Agent;

    public AgentRig(Action<AgentRig>? before = null)
    {
        Backend.Add("oled", @"\\.\DISPLAY1");
        Store = new SettingsStore(Folder, Clock);
        before?.Invoke(this);
        Agent = new AgentCore(Backend, Foreground, new RecoveryStore(Folder), Store, Autostart, Hotkey, "test", Clock, Log.Add);
        Agent.Start();
    }

    public int Advance(double milliseconds) => Clock.Advance(milliseconds, () => Agent.NextWake, Agent.Tick);

    public RawClient Connect() => new(Agent);

    public void Dispose() => Directory.Delete(Folder, recursive: true);
}

internal sealed class RawClient
{
    public readonly List<AgentMessage> Received = [];
    public readonly ClientSession Session;

    public RawClient(AgentCore agent) => Session = agent.Connect(line =>
    {
        Check.Equal((byte)'\n', line[^1]);
        Check.Equal(1, line.Count(b => b == '\n'));
        Received.Add(Protocol.DecodeMessage(line.AsSpan(0, line.Length - 1)));
    });

    public AgentMessage Last => Received[^1];
    public IEnumerable<AgentState> States => Received.Where(m => m.Event == Protocol.StateEvent).Select(m => m.State!);

    public bool SendRaw(string text) => Session.Receive(Encoding.UTF8.GetBytes(text));

    public AgentMessage Send(AgentRequest request)
    {
        int id = Received.Count + 100;
        Session.Receive(Protocol.Encode(request with { Id = id }));
        return Received.Last(m => m.Id == id);
    }
}

internal static class AgentTests
{
    private static readonly Profile Game = new() { ExeName = "game.exe", Level = 80 };

    [Test]
    private static void The_state_contains_what_the_window_shows()
    {
        using var rig = new AgentRig();
        var state = rig.Connect().Send(new() { Cmd = Protocol.GetState }).State!;
        Check.Equal("test", state.AgentVersion);
        Check.Equal(null, state.DesktopLevel);
        Check.Equal((false, false), (state.Paused, state.Autostart));
        Check.Equal((@"\\.\DISPLAY1", true, 50), (state.Displays[0].DeviceName, state.Displays[0].SupportsVibrance, state.Displays[0].Level));
        Check.Equal((null, null), (state.Error, state.Notice));
    }

    [Test]
    private static void Subscribers_hear_about_changes_and_others_do_not()
    {
        using var rig = new AgentRig();
        var window = rig.Connect();
        var other = rig.Connect();
        Check.Equal(Protocol.Version, window.Send(new() { Cmd = Protocol.Subscribe }).Protocol);
        other.Send(new() { Cmd = Protocol.SaveProfiles, Profiles = [Game] });
        Check.Equal("game.exe", window.States.Last().Profiles.Single().ExeName);
        Check.Equal(0, other.States.Count());

        string id = window.States.Last().Profiles.Single().Id;
        Check.True(id.Length > 0);
        rig.Foreground.Window = new("game.exe", @"\\.\DISPLAY1");
        rig.Agent.Controller.NotifyForegroundChanged();
        rig.Advance(200);
        Check.Equal((id, "game", 80), (window.States.Last().ActiveProfileId, window.States.Last().ActiveProfile?.DisplayName, window.States.Last().Displays[0].Level));
    }

    [Test]
    private static void Levels_take_effect_at_once_and_are_saved_a_little_later()
    {
        using var rig = new AgentRig();
        var client = rig.Connect();
        string id = client.Send(new() { Cmd = Protocol.SaveProfiles, Profiles = [Game] }).State!.Profiles[0].Id;
        rig.Foreground.Window = new("game.exe", @"\\.\DISPLAY1");
        rig.Agent.Controller.NotifyForegroundChanged();
        rig.Advance(200);
        client.Send(new() { Cmd = Protocol.SetProfileLevel, ProfileId = id, Level = 92 });
        client.Send(new() { Cmd = Protocol.SetDesktopLevel, Level = 55 });
        rig.Advance(50);
        Check.Equal(92, rig.Backend.Screens[0].Value);
        Check.True(!File.Exists(rig.Store.FilePath));
        rig.Advance(1000);
        var saved = rig.Store.Load().Settings;
        Check.Equal((55, 92), (saved.DesktopLevel, saved.Profiles[0].Level));
        rig.Advance(3000);
        Check.Equal(null, rig.Agent.NextWake);
    }

    [Test]
    private static void A_change_that_changes_nothing_is_not_saved_or_announced()
    {
        using var rig = new AgentRig();
        var client = rig.Connect();
        client.Send(new() { Cmd = Protocol.Subscribe });
        client.Send(new() { Cmd = Protocol.SetDesktopLevel, Level = null });
        client.Send(new() { Cmd = Protocol.SaveProfiles, Profiles = [] });
        client.Send(new() { Cmd = Protocol.SetPaused, Enabled = false });
        Check.Equal(0, client.States.Count());
        Check.Equal(null, rig.Agent.NextWake);
    }

    [Test]
    private static void Fields_that_a_client_leaves_out_get_sensible_values()
    {
        using var rig = new AgentRig();
        var client = rig.Connect();
        client.SendRaw("{\"id\":1,\"cmd\":\"saveProfiles\",\"profiles\":[{\"exeName\":\"cs2.exe\"}]}\n");
        var profile = client.Last.State!.Profiles.Single();
        Check.Equal((Level.DefaultForGames, true, true, "cs2"), (profile.Level, profile.OnlyGameDisplay, profile.Enabled, profile.DisplayName));
    }

    [Test]
    private static void Pausing_on_the_desktop_is_announced_too()
    {
        using var rig = new AgentRig();
        var client = rig.Connect();
        client.Send(new() { Cmd = Protocol.Subscribe });
        Check.True(client.Send(new() { Cmd = Protocol.SetPaused, Enabled = true }).State!.Paused);
        Check.Sequence([true], client.States.Select(s => s.Paused));
        rig.Agent.Paused = false; // By hotkey or tray menu.
        Check.Sequence([true, false], client.States.Select(s => s.Paused));
    }

    [Test]
    private static void A_preview_reaches_the_display()
    {
        using var rig = new AgentRig();
        rig.Connect().Send(new() { Cmd = Protocol.Preview, Level = 90, Seconds = 1e300, DisplayId = "oled" });
        rig.Advance(100);
        Check.Equal(90, rig.Backend.Screens[0].Value);
        rig.Advance(VibranceController.LongestPreview.TotalMilliseconds);
        Check.Equal(50, rig.Backend.Screens[0].Value);
    }

    [Test]
    private static void Nonsense_gets_an_answer_and_does_no_harm()
    {
        using var rig = new AgentRig();
        var client = rig.Connect();
        string[] lines =
        [
            "hello", "{", "[]", "null", "5", "\"quit\"", "{\"id\":\"x\"}", "{\"cmd\":5}", "{\"cmd\":\"quit\"", "\0\u0001", "{}", "{\"cmd\":\"format c:\"}",
            "{\"cmd\":\"setDesktopLevel\",\"level\":\"high\"}", "{\"cmd\":\"setDesktopLevel\",\"level\":99999999999}",
            "{\"cmd\":\"saveProfiles\"}", "{\"cmd\":\"saveProfiles\",\"profiles\":[{}]}", "{\"cmd\":\"saveProfiles\",\"profiles\":{}}",
            "{\"cmd\":\"setProfileLevel\",\"level\":70}", "{\"cmd\":\"setProfileLevel\",\"profileId\":\"gone\",\"level\":70}",
            "{\"cmd\":\"preview\"}", "{\"cmd\":\"preview\",\"level\":60,\"seconds\":1e999}", "{\"cmd\":\"setPaused\"}",
            new string('[', 5000)
        ];
        foreach (string line in lines)
        {
            int before = client.Received.Count;
            Check.True(client.SendRaw(line + "\n"), $"connection survives {line[..Math.Min(line.Length, 40)]}");
            Check.Equal(before + 1, client.Received.Count, $"answers to {line[..Math.Min(line.Length, 40)]}");
            Check.Equal(false, client.Last.Ok, $"answer to {line[..Math.Min(line.Length, 60)]}");
            Check.True(client.Last.Error?.Length > 0);
        }
        Check.Equal(0, rig.Backend.Writes.Count);
        Check.True(!rig.Agent.QuitRequested);
        Check.Equal(true, client.Send(new() { Cmd = Protocol.GetState }).Ok);
    }

    [Test]
    private static void Values_out_of_range_are_corrected()
    {
        using var rig = new AgentRig();
        var client = rig.Connect();
        Check.Equal(100, client.Send(new() { Cmd = Protocol.SetDesktopLevel, Level = 4000 }).State!.DesktopLevel);
        var profiles = client.Send(new()
        {
            Cmd = Protocol.SaveProfiles,
            Profiles = [Game with { Level = 1 }, Game with { Level = 90 }, new() { ExeName = "  " }, null!]
        }).State!.Profiles;
        Check.Equal(50, profiles.Single().Level);
    }

    [Test]
    private static void Lines_may_arrive_in_pieces_or_together()
    {
        using var rig = new AgentRig();
        var client = rig.Connect();
        foreach (char c in "{\"id\":1,\"cmd\":\"getState\"}\r\n") client.SendRaw(c.ToString());
        client.SendRaw("\n\n{\"id\":2,\"cmd\":\"getState\"}\n{\"id\":3,\"cmd\":\"getState\"}\n{\"id\":4,");
        client.SendRaw("\"cmd\":\"getState\"}");
        Check.Sequence([1, 2, 3], client.Received.Select(m => m.Id));
        client.SendRaw("\n");
        Check.Equal(4, client.Last.Id);
    }

    [Test]
    private static void An_endless_line_ends_the_connection()
    {
        using var rig = new AgentRig();
        var client = rig.Connect();
        client.Send(new() { Cmd = Protocol.Subscribe });
        string chunk = new('x', 4096);
        int sent = 0;
        while (client.SendRaw(chunk)) Check.True((sent += chunk.Length) <= Protocol.LongestLine);
        int received = client.Received.Count;
        rig.Agent.Paused = true;
        Check.Equal(received, client.Received.Count);
        Check.True(!client.SendRaw("{\"cmd\":\"quit\"}\n"));
        Check.True(!rig.Agent.QuitRequested);
    }

    [Test]
    private static void A_client_that_leaves_is_forgotten()
    {
        using var rig = new AgentRig();
        var client = rig.Connect();
        client.Send(new() { Cmd = Protocol.Subscribe });
        client.SendRaw("{\"cmd\":\"set"); // Gone in the middle of a line.
        client.Session.Close();
        int received = client.Received.Count;
        rig.Agent.Paused = true;
        Check.Equal(received, client.Received.Count);
        Check.True(!rig.Agent.ShowWindow());
        client.Session.Close();
    }

    [Test]
    private static void A_second_window_wakes_the_first()
    {
        using var rig = new AgentRig();
        var second = rig.Connect();
        second.Send(new() { Cmd = Protocol.Subscribe });
        Check.Equal(false, second.Send(new() { Cmd = Protocol.Show }).Shown);
        var first = rig.Connect();
        first.Send(new() { Cmd = Protocol.Subscribe });
        Check.Equal(true, second.Send(new() { Cmd = Protocol.Show }).Shown);
        Check.Equal(Protocol.ShowEvent, first.Last.Event);
        Check.True(second.Received.All(m => m.Event != Protocol.ShowEvent));
    }

    [Test]
    private static void Quit_restores_saves_and_says_goodbye()
    {
        using var rig = new AgentRig();
        var client = rig.Connect();
        client.Send(new() { Cmd = Protocol.SaveProfiles, Profiles = [Game] });
        rig.Foreground.Window = new("game.exe", @"\\.\DISPLAY1");
        rig.Agent.Controller.NotifyForegroundChanged();
        rig.Advance(200);
        Check.Equal(80, rig.Backend.Screens[0].Value);
        Check.Equal(true, client.Send(new() { Cmd = Protocol.Quit }).Ok);
        Check.True(rig.Agent.QuitRequested);
        rig.Agent.Stop();
        Check.Equal(50, rig.Backend.Screens[0].Value);
        Check.Equal(Protocol.QuitEvent, client.Last.Event);
        Check.Equal(1, rig.Store.Load().Settings.Profiles.Length);
    }

    [Test]
    private static void The_hotkey_is_checked_before_it_is_kept()
    {
        using var rig = new AgentRig();
        rig.Hotkey.Taken = "Ctrl+Alt+P";
        var client = rig.Connect();
        Check.Equal("Ctrl+Alt+V", client.Send(new() { Cmd = Protocol.SetPauseHotkey, Hotkey = " alt + CTRL+v" }).State!.PauseHotkey);
        foreach (string bad in new[] { "Ctrl+Alt+P", "V", "Shift+V", "Ctrl+", "Ctrl+A+B", "F12", "Win+V", "" })
            Check.Equal(false, client.Send(new() { Cmd = Protocol.SetPauseHotkey, Hotkey = bad }).Ok, $"hotkey '{bad}' accepted");
        Check.Equal("Ctrl+Alt+V", client.Send(new() { Cmd = Protocol.GetState }).State!.PauseHotkey);
        Check.Equal("F8", client.Send(new() { Cmd = Protocol.SetPauseHotkey, Hotkey = "f8" }).State!.PauseHotkey);
        Check.Equal(null, client.Send(new() { Cmd = Protocol.SetPauseHotkey }).State!.PauseHotkey);
    }

    [Test]
    private static void A_hotkey_that_is_taken_at_the_start_is_mentioned_and_kept()
    {
        using var rig = new AgentRig(r =>
        {
            r.Store.Save(new AppSettings { PauseHotkey = "Ctrl+Alt+V" });
            r.Hotkey.Taken = "Ctrl+Alt+V";
        });
        Check.True(rig.Agent.State.Notice?.Contains("Ctrl+Alt+V") == true);
        Check.Equal("Ctrl+Alt+V", rig.Agent.State.PauseHotkey);
    }

    [Test]
    private static void The_user_sees_levels_from_0_to_100() =>
        Check.Equal((0, 50, 70, 100), (Level.Shown(50), Level.Shown(75), Level.Shown(85), Level.Shown(100)));

    [Test]
    private static void A_failing_registry_is_an_answer_and_not_a_crash()
    {
        using var rig = new AgentRig();
        var client = rig.Connect();
        rig.Autostart.Error = new UnauthorizedAccessException("blocked by policy");
        Check.Equal("blocked by policy", client.Send(new() { Cmd = Protocol.SetAutostart, Enabled = true }).Error);
        rig.Autostart.Error = null;
        rig.Autostart.StartsAnother = true;
        Check.True(client.Send(new() { Cmd = Protocol.GetState }).State!.AnotherAutostart);
        var state = client.Send(new() { Cmd = Protocol.SetAutostart, Enabled = true }).State!;
        Check.Equal((true, false), (state.Autostart, state.AnotherAutostart));
    }

    [Test]
    private static void Settings_that_cannot_be_saved_are_mentioned_until_it_works_again()
    {
        using var rig = new AgentRig();
        var client = rig.Connect();
        client.Send(new() { Cmd = Protocol.Subscribe });
        Directory.CreateDirectory(rig.Store.FilePath + ".tmp"); // Nothing can be written there now.
        client.Send(new() { Cmd = Protocol.SetDesktopLevel, Level = 60 });
        rig.Advance(1100);
        Check.True(client.States.Last().Notice?.StartsWith("The settings cannot be saved") == true);
        Directory.Delete(rig.Store.FilePath + ".tmp");
        client.Send(new() { Cmd = Protocol.SetDesktopLevel, Level = 61 });
        rig.Advance(1100);
        Check.Equal(null, client.States.Last().Notice);
        Check.Equal(61, rig.Store.Load().Settings.DesktopLevel);
    }

    [Test]
    private static void A_failed_save_is_tried_again_at_the_end()
    {
        using var rig = new AgentRig();
        var client = rig.Connect();
        Directory.CreateDirectory(rig.Store.FilePath + ".tmp"); // Nothing can be written there now.
        client.Send(new() { Cmd = Protocol.SetDesktopLevel, Level = 60 });
        rig.Advance(1100);
        Directory.Delete(rig.Store.FilePath + ".tmp");
        rig.Agent.Stop();
        Check.Equal(60, rig.Store.Load().Settings.DesktopLevel);
    }

    [Test]
    private static void Unreadable_settings_are_never_replaced()
    {
        using var rig = new AgentRig(r =>
        {
            // A folder instead of a file: exists, but cannot be read as one. Works on every system and as any user.
            Directory.CreateDirectory(r.Store.BackupPath);
            File.WriteAllText(r.Store.FilePath, "garbage");
        });
        Check.Equal(ControllerState.Stopped == rig.Agent.Controller.State, false);
        rig.Agent.Stop();
    }

    [Test]
    private static void Imported_settings_are_saved_in_the_new_format()
    {
        using var rig = new AgentRig(r => File.WriteAllText(Path.Combine(r.Folder, "vibranceGUI.ini"), "[Settings]\ninactiveValue=63\n"));
        Check.Equal(100, rig.Agent.State.DesktopLevel);
        Check.True(rig.Agent.State.Notice is not null);
        rig.Advance(1100);
        Check.True(File.Exists(rig.Store.FilePath));
    }
}

/// <summary>The real client against a real pipe. The server here is .NET's, the core behind it is the real one.</summary>
internal static class ClientTests
{
    private sealed class PipeRig : IDisposable
    {
        public readonly AgentRig Agent = new();
        public readonly string Name = "vibranceGUI.test." + Guid.NewGuid().ToString("N");
        private readonly CancellationTokenSource _stop = new();
        public NamedPipeServerStream? Server;

        public PipeRig() => _ = ServeAsync();

        private async Task ServeAsync()
        {
            Server = new NamedPipeServerStream(Name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await Server.WaitForConnectionAsync(_stop.Token);
            ClientSession session;
            lock (Agent) session = Agent.Agent.Connect(line => Server.Write(line));
            byte[] buffer = new byte[64];
            while (await Server.ReadAsync(buffer, _stop.Token) is > 0 and int count)
                lock (Agent)
                    if (!session.Receive(buffer.AsSpan(0, count))) break;
        }

        public void Dispose()
        {
            _stop.Cancel();
            Server?.Dispose();
            Agent.Dispose();
        }
    }

    private static T Wait<T>(Task<T> task) => task.WaitAsync(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
    private static void Wait(Task task) => task.WaitAsync(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();

    [Test]
    private static void The_client_understands_the_agent()
    {
        using var rig = new PipeRig();
        using var client = Wait(AgentClient.ConnectAsync(pipeName: rig.Name));
        var states = new List<AgentState>();
        var goodbye = new TaskCompletionSource<bool>();
        client.StateChanged += states.Add;
        client.Disconnected += goodbye.SetResult;
        Check.Equal("test", Wait(client.SubscribeAsync()).AgentVersion);
        var saved = Wait(client.SaveProfilesAsync([new() { ExeName = "game.exe", Name = "Spiel ü", OnlyGameDisplay = false }]));
        Check.Equal("Spiel ü", saved.Profiles.Single().DisplayName);
        Check.Equal(77, Wait(client.SetProfileLevelAsync(saved.Profiles[0].Id, 77)).Profiles[0].Level);
        Check.Equal(60, Wait(client.SetDesktopLevelAsync(60)).DesktopLevel);
        Check.True(Wait(client.SetPausedAsync(true)).Paused);
        Check.True(Wait(client.SetAutostartAsync(true)).Autostart);
        Check.Equal("Ctrl+F5", Wait(client.SetPauseHotkeyAsync("ctrl+f5")).PauseHotkey);
        Check.True(Check.Throws<AgentException>(() => Wait(client.SetPauseHotkeyAsync("Q"))).Message.Contains("Ctrl"));
        Check.Equal(false, Wait(client.ShowOtherWindowAsync()));
        Check.Equal(60, Wait(client.GetStateAsync()).DesktopLevel);
        Check.Equal("Ctrl+F5", states.Last().PauseHotkey);

        Wait(client.QuitAsync());
        lock (rig.Agent)
        {
            Check.True(rig.Agent.Agent.QuitRequested);
            rig.Agent.Agent.Stop();
        }
        rig.Server!.Dispose();
        Check.Equal(true, Wait(goodbye.Task));
        Check.Throws<IOException>(() => Wait(client.GetStateAsync()));
    }

    [Test]
    private static void An_agent_that_disappears_is_noticed()
    {
        using var rig = new PipeRig();
        using var client = Wait(AgentClient.ConnectAsync(pipeName: rig.Name));
        var goodbye = new TaskCompletionSource<bool>();
        client.Disconnected += goodbye.SetResult;
        Wait(client.SubscribeAsync());
        rig.Server!.Dispose();
        Check.Equal(false, Wait(goodbye.Task));
    }

    [Test]
    private static void Many_requests_at_once_get_their_own_answers()
    {
        using var rig = new PipeRig();
        using var client = Wait(AgentClient.ConnectAsync(pipeName: rig.Name));
        var answers = Enumerable.Range(50, 51).Select(level => (level, client.SetDesktopLevelAsync(level))).ToArray();
        foreach (var (level, answer) in answers) Check.Equal(level, Wait(answer).DesktopLevel);
    }

    [Test]
    private static void The_agent_is_started_if_there_is_none()
    {
        PipeRig? rig = null;
        string name = "vibranceGUI.test." + Guid.NewGuid().ToString("N");
        int started = 0;
        Check.Throws<TimeoutException>(() => Wait(AgentClient.ConnectAsync(() => started++, TimeSpan.FromMilliseconds(600), name)));
        Check.Equal(1, started);
        using (rig = new PipeRig())
        {
            using var client = Wait(AgentClient.ConnectAsync(() => started++, pipeName: rig.Name));
            Check.Equal(1, started);
        }
    }
}
