using System.Runtime.CompilerServices;

namespace VibranceGui.Tests;

/// <summary>
/// Anti-cheat drivers watch who touches a game. These rules are easy to break by accident, for example with a property
/// of System.Diagnostics.Process that opens a handle, so they are checked.
/// </summary>
internal static class SourceTests
{
    private static readonly (string Text, string Reason)[] Forbidden =
    [
        ("OpenProcess(", "opens a handle to another process"),
        ("NtOpenProcess", "opens a handle to another process"),
        (".MainModule", "opens the process and reads its memory"),
        (".Modules", "opens the process and reads its memory"),
        ("GetProcesses(", "invites using properties that open handles; use RunningPrograms instead"),
        ("GetProcessById(", "invites using properties that open handles; use RunningPrograms instead"),
        ("GetProcessesByName(", "invites using properties that open handles; use RunningPrograms instead"),
        ("ReadProcessMemory", "reads the memory of another process"),
        ("WriteProcessMemory", "changes the memory of another process"),
        ("VirtualAllocEx", "changes the memory of another process"),
        ("CreateRemoteThread", "runs code in another process"),
        ("SetWindowsHookEx", "loads code into other processes or listens to the keyboard"),
        ("GetAsyncKeyState", "listens to the keyboard"),
        ("requireAdministrator", "asks for administrator rights"),
        ("highestAvailable", "asks for administrator rights")
    ];

    [Test]
    private static void No_source_file_uses_what_an_anti_cheat_would_object_to()
    {
        string src = Path.GetFullPath(Path.Combine(Here(), "..", "..", "src"));
        var separator = Path.DirectorySeparatorChar;
        var files = Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories)
            .Where(f => Path.GetExtension(f) is ".cs" or ".manifest" or ".xaml")
            .Where(f => !f.Contains($"{separator}obj{separator}") && !f.Contains($"{separator}bin{separator}"))
            .ToArray();
        Check.True(files.Length > 10, "the source files are found");
        var found = files.SelectMany(file => File.ReadLines(file).SelectMany((line, number) => Forbidden
            .Where(rule => line.Contains(rule.Text, StringComparison.Ordinal))
            .Select(rule => $"{Path.GetRelativePath(src, file)}:{number + 1} {rule.Text} {rule.Reason}"))).ToArray();
        Check.True(found.Length == 0, string.Join("; ", found));
    }

    private static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
}
