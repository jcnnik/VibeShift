using VibranceGui.Probe;

namespace VibranceGui.Tests;

internal static class ProbeTests
{
    private static (bool Ok, string Output, FakeBackend Backend) Run(string args, Action<FakeBackend>? prepare = null, Action<FakeBackend>? whileWaiting = null)
    {
        var backend = new FakeBackend();
        backend.Add("oled", @"\\.\DISPLAY1", 57);
        backend.Add("office", @"\\.\DISPLAY2", 100);
        backend.Add("tv", @"\\.\DISPLAY3").Range = default;
        prepare?.Invoke(backend);
        Check.True(Arguments.TryParse(args.Split(' ', StringSplitOptions.RemoveEmptyEntries), out var arguments), $"arguments '{args}'");
        var output = new StringWriter();
        bool ok = Actions.Run(backend, arguments, output, _ => whileWaiting?.Invoke(backend));
        return (ok, output.ToString(), backend);
    }

    [Test]
    private static void Looking_changes_nothing()
    {
        var (ok, output, backend) = Run("");
        Check.True(ok);
        Check.Equal(0, backend.Writes.Count);
        Check.True(output.Contains("57% (driver value 57") && output.Contains("not supported"), output);
    }

    [Test]
    private static void The_test_goes_one_step_and_back()
    {
        var (ok, _, backend) = Run("--test");
        Check.True(ok);
        Check.Sequence(["oled=58", "oled=57", "office=99", "office=100"], backend.Writes);
    }

    [Test]
    private static void The_test_notices_a_driver_that_refuses()
    {
        var (ok, output, backend) = Run("--test --display 1", b => b.Screens[0].RejectWrites = true);
        Check.True(!ok && output.Contains("refused"), output);
        Check.Equal(100, backend.Screens[1].Value);
    }

    [Test]
    private static void Hold_restores_even_if_waiting_fails()
    {
        var seen = new List<int>();
        var (ok, _, backend) = Run("--hold 80 5 --display 1", whileWaiting: b => seen.Add(b.Screens[0].Value));
        Check.True(ok);
        Check.Sequence([80], seen);
        Check.Equal(57, backend.Screens[0].Value);

        FakeBackend? kept = null;
        Check.Throws<InvalidOperationException>(() => Run("--hold 80 5", b => kept = b, _ => throw new InvalidOperationException()));
        Check.Sequence([57, 100, 50], kept!.Screens.Select(s => s.Value));
    }

    [Test]
    private static void Unclear_arguments_are_refused()
    {
        foreach (string args in new[] { "--hold", "--hold 100", "--hold 20 5", "--hold 80 0", "--test --hold 80 5", "--display x", "--tset", "80" })
            Check.True(!Arguments.TryParse(args.Split(' '), out _), $"'{args}' refused");
        var (ok, output, backend) = Run("--test --display 9");
        Check.True(!ok && output.Contains("no display 9"));
        Check.True(!Run("--test --display 3").Ok);
        Check.Equal(0, backend.Writes.Count);
    }
}
