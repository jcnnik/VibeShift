using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using VibeShift.Core;
using VibeShift.Ipc;
using VibeShift.Windows;

namespace VibeShift.Tests;

/// <summary>
/// Structure layouts are compared on every system. The expected numbers come from the Windows headers (x64).
/// </summary>
internal static unsafe class LayoutTests
{
    [Test]
    private static void Structures_have_the_size_windows_expects()
    {
        Check.Equal(20, sizeof(DisplayNames.DeviceInfoHeader));
        Check.Equal(72, sizeof(DisplayNames.PathInfo));
        Check.Equal(64, sizeof(DisplayNames.ModeInfo));
        Check.Equal(84, sizeof(DisplayNames.SourceName));
        Check.Equal(420, sizeof(DisplayNames.TargetName));
        Check.Equal(32, sizeof(DisplayNames.ColorInfo));
        Check.Equal(36, sizeof(DisplayNames.ColorInfo2));
        Check.Equal(568, sizeof(ProcessNames.ProcessEntry));
        Check.Equal(24, sizeof(ProcessNames.ProcessIdInformation));
        Check.Equal(104, sizeof(ForegroundWatcher.MonitorInfo));
        Check.Equal(24, sizeof(PipeServer.SecurityAttributes));
        Check.Equal(32, sizeof(NativeOverlapped));
        Check.Equal(16, sizeof(DvcInfo));
        Check.Equal(20, sizeof(DvcInfoEx));
        Check.Equal(48, sizeof(Agent.Native.Message));
        Check.Equal(80, sizeof(Agent.Native.WindowClass));
        Check.Equal(976, sizeof(Agent.Native.NotifyIconData));
        Check.Equal(104, sizeof(Agent.Native.StartupInfo));
        Check.Equal(24, sizeof(Agent.Native.ProcessInformation));
    }

    [Test]
    private static void Fields_are_where_windows_puts_them()
    {
        DisplayNames.PathInfo path;
        Check.Equal(20, Offset(&path, &path.TargetAdapter));
        Check.Equal(28, Offset(&path, &path.TargetId));
        Check.Equal(60, Offset(&path, &path.TargetAvailable));
        Check.Equal(68, Offset(&path, &path.Flags));
        DisplayNames.TargetName target;
        Check.Equal(36, Offset(&target, target.FriendlyName));
        Check.Equal(164, Offset(&target, target.DevicePath));
        ProcessNames.ProcessEntry entry;
        Check.Equal(44, Offset(&entry, entry.ExeFile));
        ProcessNames.ProcessIdInformation request;
        Check.Equal(16, Offset(&request, &request.Buffer));
        ForegroundWatcher.MonitorInfo monitor;
        Check.Equal(40, Offset(&monitor, monitor.Device));
        Agent.Native.WindowClass windowClass;
        Check.Equal(64, Offset(&windowClass, &windowClass.ClassName));
        Agent.Native.NotifyIconData icon;
        Check.Equal(40, Offset(&icon, icon.Tip));
        Check.Equal(816, Offset(&icon, &icon.Version));
        Check.Equal(968, Offset(&icon, &icon.BalloonIcon));
        NativeOverlapped overlapped;
        Check.Equal(24, Offset(&overlapped, &overlapped.EventHandle));
    }

    [Test]
    private static void Nvapi_versions_contain_size_and_number()
    {
        Check.Equal(0x10010u, NvApi.MakeVersion(sizeof(DvcInfo)));
        Check.Equal(0x10014u, NvApi.MakeVersion(sizeof(DvcInfoEx)));
    }

    private static int Offset(void* start, void* field) => (int)((byte*)field - (byte*)start);
}

/// <summary>
/// Calls the real Windows functions. Skipped elsewhere. None of these tests needs an NVIDIA GPU or changes a setting.
/// </summary>
internal static class WindowsSmokeTests
{
    [Test]
    private static void The_own_process_is_found_by_id()
    {
        Check.NeedsWindows();
        uint id = (uint)Environment.ProcessId;
        string expected = Path.GetFileName(Environment.ProcessPath!).ToLowerInvariant();
        Check.Equal(expected, ProcessNames.FileName(id)?.ToLowerInvariant());
        Check.Equal(expected, ProcessNames.List()[id].ToLowerInvariant());
        string? path = ProcessNames.FullPath(id);
        Check.True(path is not null && File.Exists(path), $"path of the own process, got '{path}'");
        Check.Equal(expected, Path.GetFileName(path!).ToLowerInvariant());
        Check.Equal(null, ProcessNames.FileName(uint.MaxValue - 3));
    }

    [Test]
    private static void The_watcher_starts_reads_and_stops()
    {
        Check.NeedsWindows();
        for (int i = 0; i < 3; i++)
        {
            using var watcher = new ForegroundWatcher(_ => { });
            Check.True(watcher.HookActive);
            watcher.Read(); // Null without an interactive desktop, but it must not fail.
        }
    }

    [Test]
    private static void Lists_of_monitors_and_programs_can_be_read()
    {
        Check.NeedsWindows();
        foreach (var (name, monitor) in DisplayNames.Query())
            Console.WriteLine($"      {name}: '{monitor.Name}', primary {monitor.Primary}, HDR {monitor.Hdr?.ToString() ?? "unknown"}");
        Check.True(RunningPrograms.List().All(p => p.ExeName.Length > 0));
    }

    [Test]
    private static void A_missing_nvidia_driver_is_explained()
    {
        Check.NeedsWindows();
        if (NativeLibrary.TryLoad("nvapi64.dll", out _)) throw new Skipped("there is an NVIDIA driver");
        using var backend = new NvidiaBackend();
        Check.True(Check.Throws<NotSupportedException>(() => backend.GetDisplays()).Message.Contains("nvapi64.dll"));
    }

    [Test]
    private static void An_autostart_entry_that_was_switched_off_is_recognized()
    {
        Check.True(Autostart.IsSwitchedOff([3, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8]));
        foreach (byte[]? on in new[] { null, [], [2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], new byte[] { 6 } }) Check.True(!Autostart.IsSwitchedOff(on));
    }

    [Test]
    private static void Switching_autostart_on_overrides_the_task_manager()
    {
        Check.NeedsWindows();
        string root = @"Software\VibeShift-test-" + Guid.NewGuid().ToString("N");
        try
        {
            var autostart = new Autostart(@"C:\v\VibeShift.Agent.exe", root);
            Check.True(!autostart.IsEnabled);
            autostart.Set(true);
            Check.True(autostart.IsEnabled);
            using (var approval = Registry.CurrentUser.CreateSubKey(root + @"\Explorer\StartupApproved\Run"))
                approval.SetValue("VibeShift", new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
            Check.True(!autostart.IsEnabled);
            autostart.Set(true);
            Check.True(autostart.IsEnabled);
            autostart.Set(false);
            autostart.Set(false);
            Check.True(!autostart.IsEnabled);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false);
        }
    }

    [Test]
    private static void Autostart_takes_the_place_of_the_original()
    {
        Check.NeedsWindows();
        string root = @"Software\VibeShift-test-" + Guid.NewGuid().ToString("N");
        try
        {
            var autostart = new Autostart(@"C:\v\VibeShift.Agent.exe", root);
            Check.True(!autostart.StartsAnother);
            using (var run = Registry.CurrentUser.CreateSubKey(root + @"\Run")) run.SetValue("vibranceGUI", "\"C:\\old\\vibranceGUI.exe\" -minimized");
            Check.Equal((false, true), (autostart.IsEnabled, autostart.StartsAnother));
            using (var approval = Registry.CurrentUser.CreateSubKey(root + @"\Explorer\StartupApproved\Run")) approval.SetValue("vibranceGUI", new byte[] { 3 });
            Check.Equal((false, false), (autostart.IsEnabled, autostart.StartsAnother));
            using (var approval = Registry.CurrentUser.CreateSubKey(root + @"\Explorer\StartupApproved\Run")) approval.DeleteValue("vibranceGUI");
            autostart.Set(true);
            Check.Equal((true, false), (autostart.IsEnabled, autostart.StartsAnother));
            using (var run = Registry.CurrentUser.OpenSubKey(root + @"\Run")) Check.Sequence(["VibeShift"], run!.GetValueNames());
            new Autostart(@"C:\moved\VibeShift.Agent.exe", root).Set(true);
            Check.Equal((false, true), (autostart.IsEnabled, autostart.StartsAnother));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false);
        }
    }

    [Test]
    private static void The_start_menu_entry_opens_the_program()
    {
        Check.NeedsWindows();
        string folder = Directory.CreateTempSubdirectory("vibeshift-test-").FullName;
        try
        {
            var menu = new StartMenu(folder, @"C:\v\VibeShift.exe");
            Check.True(!menu.HasEntry);
            menu.Set(true);
            Check.True(menu.HasEntry);
            Check.Equal(@"C:\v\VibeShift.exe", Target());
            new StartMenu(folder, @"C:\moved ü\VibeShift.exe").Set(true);
            Check.Equal(@"C:\moved ü\VibeShift.exe", Target());
            menu.Set(false);
            menu.Set(false);
            Check.True(!menu.HasEntry);
            Check.Throws<IOException>(() => new StartMenu(Path.Combine(folder, "missing"), @"C:\v\VibeShift.exe").Set(true));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        // Read by Windows itself and not by the code that wrote it.
        string Target()
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            return shell.CreateShortcut(Path.Combine(folder, "VibeShift.lnk")).TargetPath;
        }
    }

    [Test]
    private static void Only_the_window_of_the_original_is_asked_to_close()
    {
        const string forms = "WindowsForms10.Window.8.app.0.141b42a_r6_ad1";
        Check.True(OriginalProgram.IsMainWindow(forms, "vibranceGUI (NVIDIA, 2.5.0.0) "));
        Check.True(OriginalProgram.IsMainWindow("vibranceGUI.Agent", "vibranceGUI.Agent"));
        Check.True(!OriginalProgram.IsMainWindow(forms, "vibranceGUI Process Explorer"));
        Check.True(!OriginalProgram.IsMainWindow("VibeShift.Agent", "VibeShift.Agent"));
        Check.True(!OriginalProgram.IsMainWindow("HwndWrapper[VibeShift;;1]", "VibeShift"));
        Check.True(!OriginalProgram.IsMainWindow("Chrome_WidgetWin_1", "vibranceGUI (fork) - Browser"));
    }

    [Test]
    private static void The_autostart_command_is_quoted() =>
        Check.Equal("\"C:\\Program Files\\v\\VibeShift.Agent.exe\"", new Autostart(@"C:\Program Files\v\VibeShift.Agent.exe").Command);
}

/// <summary>
/// Runs the finished agent with a display that only exists in memory. Set VIBESHIFT_AGENT to the path of the exe.
/// </summary>
internal static class AgentProcessTests
{
    private sealed class Running : IDisposable
    {
        public readonly string Folder = Directory.CreateTempSubdirectory("vibeshift-test-").FullName;
        public readonly string Pipe = "VibeShift.test." + Guid.NewGuid().ToString("N");
        public readonly Process Process;

        public Running()
        {
            Check.NeedsWindows();
            string exe = Environment.GetEnvironmentVariable("VIBESHIFT_AGENT") ?? throw new Skipped("VIBESHIFT_AGENT is not set");
            Process = Process.Start(exe, ["--fake-display", "--data", Folder, "--pipe", Pipe])!;
        }

        public AgentClient Connect() => Wait(AgentClient.ConnectAsync(pipeName: Pipe));

        public void Dispose()
        {
            if (!Process.HasExited) Process.Kill();
            Process.WaitForExit();
            string log = Path.Combine(Folder, "VibeShift.log");
            if (File.Exists(log)) Console.WriteLine("      agent log: " + File.ReadAllText(log).Trim());
            Directory.Delete(Folder, recursive: true);
        }
    }

    private static T Wait<T>(Task<T> task) => task.WaitAsync(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
    private static void Wait(Task task) => task.WaitAsync(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();

    [Test]
    private static void The_agent_answers_changes_levels_and_quits()
    {
        using var agent = new Running();
        using var client = agent.Connect();
        var goodbye = new TaskCompletionSource<bool>();
        var preview = new TaskCompletionSource<int>();
        client.Disconnected += goodbye.SetResult;
        client.StateChanged += s => { if (s.Displays[0].InPreview) preview.TrySetResult(s.Displays[0].Level); };
        Check.Equal("Fake display", Wait(client.SubscribeAsync()).Displays.Single().FriendlyName);
        Wait(client.PreviewAsync(88, 5));
        Check.Equal(88, Wait(preview.Task));
        var profiles = Enumerable.Range(0, 200).Select(i => new Profile { ExeName = $"game{i}.exe", Name = new string('n', 200) });
        Check.Equal(200, Wait(client.SaveProfilesAsync(profiles)).Profiles.Length); // Larger than every buffer.
        Wait(client.QuitAsync());
        Check.Equal(true, Wait(goodbye.Task));
        Check.True(agent.Process.WaitForExit(5000));
        Check.Equal(0, agent.Process.ExitCode);
        Check.Equal(200, new SettingsStore(agent.Folder).Load().Settings.Profiles.Length);
        Check.True(!File.Exists(Path.Combine(agent.Folder, "restore.json")));
    }

    [Test]
    private static void The_agent_notices_a_program_that_comes_to_the_front()
    {
        using var agent = new Running();
        using var client = agent.Connect();
        var levels = new List<int>();
        client.StateChanged += s => { lock (levels) levels.Add(s.Displays[0].Level); };
        Wait(client.SubscribeAsync());
        Wait(client.SaveProfilesAsync([new() { ExeName = "charmap.exe", Level = 91, OnlyGameDisplay = false }]));

        using var watcher = new ForegroundWatcher(_ => { });
        using (var program = Process.Start(new ProcessStartInfo("charmap.exe") { UseShellExecute = true })!)
        {
            try
            {
                if (!Until(() => watcher.Read()?.ExeName.Equals("charmap.exe", StringComparison.OrdinalIgnoreCase) == true))
                    throw new Skipped("this session cannot bring a window to the front");
                Check.True(Until(() => { lock (levels) return levels.Contains(91); }), "the agent reacted to the window");
            }
            finally
            {
                program.Kill();
            }
        }
        Wait(client.QuitAsync());

        static bool Until(Func<bool> condition)
        {
            for (int i = 0; i < 100; i++)
            {
                if (condition()) return true;
                Thread.Sleep(100);
            }
            return false;
        }
    }

    [Test]
    private static void Clients_can_come_and_go()
    {
        using var agent = new Running();
        for (int i = 0; i < 20; i++)
        {
            using var client = agent.Connect();
            Check.True(Wait(client.GetStateAsync()).AgentVersion.Length > 0);
        }
        var several = Enumerable.Range(0, 3).Select(_ => agent.Connect()).ToArray();
        foreach (var client in several) Wait(client.SubscribeAsync());
        Check.Equal(true, Wait(several[0].ShowOtherWindowAsync()));
        foreach (var client in several) client.Dispose();
        using var last = agent.Connect();
        Wait(last.QuitAsync());
        Check.True(agent.Process.WaitForExit(5000));
    }

    [Test]
    private static void A_killed_agent_leaves_a_note_and_the_next_one_reads_it()
    {
        using var agent = new Running();
        using var client = agent.Connect();
        Wait(client.PreviewAsync(88, 20));
        string note = Path.Combine(agent.Folder, "restore.json");
        for (int i = 0; i < 50 && !File.Exists(note); i++) Thread.Sleep(50);
        agent.Process.Kill();
        agent.Process.WaitForExit();
        Check.Equal(88, new RecoveryStore(agent.Folder).Load().Single().Applied);
    }
}
