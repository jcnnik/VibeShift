using Microsoft.Win32;
using VibeShift.Core;

namespace VibeShift.Windows;

/// <summary>
/// The entry in the current user's Run key. The original vibranceGUI has one of its own. Only one of the two
/// programs can run, so switching this one on removes the other entry.
/// </summary>
public sealed class Autostart : IAutostart
{
    private const string CurrentVersion = @"SOFTWARE\Microsoft\Windows\CurrentVersion";
    private const string EntryName = "VibeShift", OldEntryName = "vibranceGUI";

    private readonly string _runKey;
    private readonly string _approvalKey;

    public Autostart(string exePath) : this(exePath, CurrentVersion) { }

    /// <param name="root">Another place in the registry, for tests.</param>
    internal Autostart(string exePath, string root)
    {
        Command = $"\"{exePath}\"";
        _runKey = root + @"\Run";
        _approvalKey = root + @"\Explorer\StartupApproved\Run";
    }

    internal string Command { get; }

    /// <summary>True only if the entry starts exactly this program, not an older copy elsewhere, and is not switched off.</summary>
    public bool IsEnabled => ActiveCommand(EntryName) is { } command && IsOwn(command);

    public bool StartsAnother => ActiveCommand(OldEntryName) is not null || (ActiveCommand(EntryName) is { } command && !IsOwn(command));

    private bool IsOwn(string command) => string.Equals(command, Command, StringComparison.OrdinalIgnoreCase);

    /// <summary>What Windows starts, or null if there is no entry or it is switched off.</summary>
    private string? ActiveCommand(string entry)
    {
        using var run = Registry.CurrentUser.OpenSubKey(_runKey);
        if (run?.GetValue(entry) is not string command) return null;
        using var approval = Registry.CurrentUser.OpenSubKey(_approvalKey);
        return IsSwitchedOff(approval?.GetValue(entry) as byte[]) ? null : command;
    }

    public void Set(bool enabled)
    {
        using var run = Registry.CurrentUser.CreateSubKey(_runKey);
        if (!enabled)
        {
            run.DeleteValue(EntryName, throwOnMissingValue: false);
            return;
        }
        run.SetValue(EntryName, Command);
        run.DeleteValue(OldEntryName, throwOnMissingValue: false);
        // The user wants it on again, whatever was chosen in the Task Manager before.
        using var approval = Registry.CurrentUser.OpenSubKey(_approvalKey, writable: true);
        approval?.DeleteValue(EntryName, throwOnMissingValue: false);
    }

    /// <summary>
    /// The Task Manager and the Settings leave the entry alone and note next to it that it is switched off: in the first
    /// byte, an odd number means off.
    /// </summary>
    internal static bool IsSwitchedOff(byte[]? approval) => approval is [var first, ..] && (first & 1) != 0;
}
