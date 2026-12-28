using VibranceGui.Agent;

namespace VibranceGui.Tests;

internal static class IconKeeperTests
{
    /// <summary>A taskbar that can be slow: the call then fails, whether or not it has an effect.</summary>
    private sealed class Taskbar
    {
        public bool Exists = true, TimesOut, AddsAnyway;
        public string? Icon;
        public int Version, Calls;
        public readonly IconKeeper Keeper;

        public Taskbar() => Keeper = new IconKeeper(Call);

        private bool Call(IconCall call, string text)
        {
            Calls++;
            if (!Exists) return false;
            bool ok = call == IconCall.Add ? Icon is null : Icon is not null;
            if (ok && (!TimesOut || AddsAnyway))
            {
                if (call == IconCall.SetVersion) Version = 4;
                else Icon = text;
            }
            return ok && !TimesOut;
        }

        public void Restart() => (Icon, Version, Exists) = (null, 0, true);
    }

    [Test]
    private static void Normally_the_icon_is_there_at_once_and_changes_only_with_its_text()
    {
        var bar = new Taskbar();
        bar.Keeper.Show("a");
        Check.Equal(("a", 4, false), (bar.Icon, bar.Version, bar.Keeper.NeedsRetry));
        int calls = bar.Calls;
        bar.Keeper.Show("a");
        Check.Equal(calls, bar.Calls);
        bar.Keeper.Show("b");
        Check.Equal(("b", calls + 1), (bar.Icon, bar.Calls));
    }

    [Test]
    private static void An_icon_that_was_added_in_spite_of_a_timeout_is_found()
    {
        var bar = new Taskbar { TimesOut = true, AddsAnyway = true };
        bar.Keeper.Show("a");
        Check.True(bar.Keeper.NeedsRetry);
        bar.TimesOut = false;
        bar.Keeper.Retry();
        Check.Equal(("a", 4, false), (bar.Icon, bar.Version, bar.Keeper.NeedsRetry));
    }

    [Test]
    private static void A_missing_taskbar_is_waited_for_but_not_forever()
    {
        var bar = new Taskbar { Exists = false };
        bar.Keeper.Show("a");
        int retries = 0;
        for (; bar.Keeper.NeedsRetry; retries++) bar.Keeper.Retry();
        Check.True(retries is > 10 and < 30, $"{retries} retries");
        bar.Exists = true;
        bar.Keeper.Show("b");
        Check.Equal(("b", 4), (bar.Icon, bar.Version));
    }

    [Test]
    private static void A_new_taskbar_gets_the_icon_with_the_latest_text()
    {
        var bar = new Taskbar();
        bar.Keeper.Show("a");
        bar.Restart();
        bar.Keeper.Show("b", newTaskbar: true);
        Check.Equal(("b", 4), (bar.Icon, bar.Version));
        bar.Keeper.Show("b", newTaskbar: true); // Windows also announces a "new" taskbar when only the scaling changed.
        Check.Equal(("b", 4, false), (bar.Icon, bar.Version, bar.Keeper.NeedsRetry));
    }

    [Test]
    private static void An_icon_that_got_lost_unnoticed_comes_back_with_the_next_text()
    {
        var bar = new Taskbar();
        bar.Keeper.Show("a");
        bar.Restart();
        bar.Keeper.Show("b");
        Check.Equal(("b", 4), (bar.Icon, bar.Version));
    }
}
