using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using Microsoft.Win32;

namespace VibranceGui.App;

internal enum LookChoice { System, Light, Dark }

/// <summary>Light or dark. The choice belongs to the window alone, so it is not part of the agent's settings.</summary>
internal static class Look
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "vibranceGUI", "window.json");

    public static LookChoice Choice { get; private set; }

    public static bool IsDark { get; private set; }

    /// <summary>Reads the saved choice and applies it.</summary>
    public static void Load()
    {
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize(File.ReadAllBytes(FilePath), LookJson.Default.LookFile) is { } saved)
                Choice = Enum.IsDefined(saved.Look) ? saved.Look : LookChoice.System;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Not worth a message: the window then follows Windows.
        }
        Apply();
    }

    /// <summary>Applies and saves a choice.</summary>
    public static void Set(LookChoice choice)
    {
        Choice = choice;
        Apply();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllBytes(FilePath, JsonSerializer.SerializeToUtf8Bytes(new LookFile(choice), LookJson.Default.LookFile));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // It still applies until the window is closed.
        }
    }

    /// <summary>Applies a choice without saving it.</summary>
    public static void Preview(LookChoice choice)
    {
        Choice = choice;
        Apply();
    }

    /// <summary>Call when Windows reports changed settings: the user may have switched between light and dark.</summary>
    public static void OnWindowsChanged()
    {
        if (Choice == LookChoice.System && WindowsIsDark() != IsDark) Apply();
    }

    private static void Apply()
    {
        IsDark = Choice == LookChoice.Dark || (Choice == LookChoice.System && WindowsIsDark());
        var source = new Uri($"/vibranceGUI;component/Look/{(IsDark ? "Dark" : "Light")}.xaml", UriKind.Relative);
        Application.Current.Resources.MergedDictionaries[0] = new ResourceDictionary { Source = source };
    }

    private static bool WindowsIsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue("AppsUseLightTheme") is 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }
}

internal sealed record LookFile(LookChoice Look);

[JsonSourceGenerationOptions(UseStringEnumConverter = true, WriteIndented = true)]
[JsonSerializable(typeof(LookFile))]
internal sealed partial class LookJson : JsonSerializerContext;
