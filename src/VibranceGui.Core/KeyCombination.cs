using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace VibranceGui.Core;

/// <summary>A hotkey such as "Ctrl+Alt+V", as text and in the form RegisterHotKey expects.</summary>
public readonly record struct KeyCombination(uint Modifiers, uint VirtualKey, string Text)
{
    private const uint Alt = 1, Control = 2, Shift = 4;
    private const uint F1 = 0x70, F12 = 0x7B, F24 = 0x87;

    private static readonly (string Name, uint Key)[] Named =
    [
        ("Space", 0x20), ("PageUp", 0x21), ("PageDown", 0x22), ("End", 0x23), ("Home", 0x24),
        ("Left", 0x25), ("Up", 0x26), ("Right", 0x27), ("Down", 0x28), ("Insert", 0x2D), ("Delete", 0x2E), ("Pause", 0x13)
    ];

    /// <param name="problem">Why it cannot be used, ready to be shown.</param>
    public static bool TryParse(string text, out KeyCombination result, [NotNullWhen(false)] out string? problem)
    {
        result = default;
        uint modifiers = 0, key = 0;
        string keyName = "";
        foreach (string part in text.Split('+', StringSplitOptions.TrimEntries))
        {
            uint modifier = part.ToUpperInvariant() switch { "CTRL" or "CONTROL" => Control, "ALT" => Alt, "SHIFT" => Shift, _ => 0 };
            if (modifier != 0)
            {
                modifiers |= modifier;
            }
            else if (key != 0 || !TryParseKey(part, out key, out keyName))
            {
                problem = $"\"{text}\" is not a key combination like Ctrl+Alt+V.";
                return false;
            }
        }

        if (key == 0) problem = "A key is missing after Ctrl, Alt or Shift.";
        else if (key == F12) problem = "F12 is reserved by Windows.";
        else if (key is < F1 or > F24 && (modifiers & (Control | Alt)) == 0) problem = "Combine the key with Ctrl or Alt, or use a function key.";
        else problem = null;
        if (problem is not null) return false;

        string prefix = ((modifiers & Control) != 0 ? "Ctrl+" : "") + ((modifiers & Alt) != 0 ? "Alt+" : "") + ((modifiers & Shift) != 0 ? "Shift+" : "");
        result = new KeyCombination(modifiers, key, prefix + keyName);
        return true;
    }

    private static bool TryParseKey(string text, out uint key, out string name)
    {
        key = 0;
        name = text.ToUpperInvariant();
        if (name.Length == 1 && (char.IsAsciiLetterUpper(name[0]) || char.IsAsciiDigit(name[0])))
        {
            key = name[0];
            return true;
        }
        if (name.StartsWith('F') && uint.TryParse(name.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out uint number) && number is >= 1 and <= 24)
        {
            key = F1 + number - 1;
            return true;
        }
        foreach (var (candidate, code) in Named)
        {
            if (!candidate.Equals(text, StringComparison.OrdinalIgnoreCase)) continue;
            key = code;
            name = candidate;
            return true;
        }
        return false;
    }
}
