using Microsoft.Win32;
using VibranceGui.Core;

namespace VibranceGui.Windows;

/// <summary>
/// The entry in the current user's Run key. It has the same name as the one of the original vibranceGUI, so switching
/// over does not start both.
/// </summary>
public sealed class Autostart : IAutostart
{
    private const string CurrentVersion = @"SOFTWARE\Microsoft\Windows\CurrentVersion";
    private const string EntryName = "vibranceGUI";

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
    public bool IsEnabled
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(_runKey);
            if (!string.Equals(run?.GetValue(EntryName) as string, Command, StringComparison.OrdinalIgnoreCase)) return false;
            using var approval = Registry.CurrentUser.OpenSubKey(_approvalKey);
            return !IsSwitchedOff(approval?.GetValue(EntryName) as byte[]);
        }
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
        // The user wants it on again, whatever was chosen in the Task Manager before. That may even have been about the
        // original, because its entry has the same name.
        using var approval = Registry.CurrentUser.OpenSubKey(_approvalKey, writable: true);
        approval?.DeleteValue(EntryName, throwOnMissingValue: false);
    }

    /// <summary>
    /// The Task Manager and the Settings leave the entry alone and note next to it that it is switched off: in the first
    /// byte, an odd number means off.
    /// </summary>
    internal static bool IsSwitchedOff(byte[]? approval) => approval is [var first, ..] && (first & 1) != 0;
}
