using Microsoft.Win32;
using VibranceGui.Core;

namespace VibranceGui.Windows;

/// <summary>
/// The entry in the current user's Run key. It has the same name as the one of the original vibranceGUI, so switching
/// over does not start both.
/// </summary>
public sealed class Autostart(string exePath) : IAutostart
{
    private const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string EntryName = "vibranceGUI";

    internal string Command { get; } = $"\"{exePath}\"";

    /// <summary>True only if the entry starts exactly this program, not an older copy elsewhere.</summary>
    public bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return string.Equals(key?.GetValue(EntryName) as string, Command, StringComparison.OrdinalIgnoreCase);
        }
    }

    public void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(EntryName, Command);
        else key.DeleteValue(EntryName, throwOnMissingValue: false);
    }
}
