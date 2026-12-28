using System.Reflection;
using System.Runtime.CompilerServices;

namespace VibranceGui.Tests;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class TestAttribute : Attribute;

internal sealed class CheckFailed(string message) : Exception(message);

internal sealed class Skipped(string reason) : Exception(reason);

internal static class Check
{
    public static void NeedsWindows()
    {
        if (!OperatingSystem.IsWindows()) throw new Skipped("needs Windows");
    }

    public static T Throws<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (T ex)
        {
            return ex;
        }
        throw new CheckFailed($"{typeof(T).Name} was expected");
    }

    public static void Equal<T>(T expected, T actual, [CallerArgumentExpression(nameof(actual))] string? what = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new CheckFailed($"{what}: expected {Show(expected)}, got {Show(actual)}");
    }

    public static void Sequence<T>(IEnumerable<T> expected, IEnumerable<T> actual, [CallerArgumentExpression(nameof(actual))] string? what = null)
    {
        if (!expected.SequenceEqual(actual))
            throw new CheckFailed($"{what}: expected [{string.Join(", ", expected)}], got [{string.Join(", ", actual)}]");
    }

    public static void True(bool condition, [CallerArgumentExpression(nameof(condition))] string? what = null)
    {
        if (!condition) throw new CheckFailed($"not true: {what}");
    }

    private static string Show<T>(T value) => value?.ToString() ?? "null";
}

internal static class Program
{
    private static int Main(string[] args)
    {
        string filter = args.FirstOrDefault() ?? "";
        var tests = Assembly.GetExecutingAssembly().GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public))
            .Where(m => m.GetCustomAttribute<TestAttribute>() is not null)
            .Select(m => (Name: $"{m.DeclaringType!.Name}.{m.Name}", Run: m.CreateDelegate<Action>()))
            .Where(t => t.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .ToArray();

        int failed = 0, skipped = 0;
        foreach (var (name, run) in tests)
        {
            try
            {
                run();
                Console.WriteLine($"ok    {name}");
            }
            catch (Skipped ex)
            {
                skipped++;
                Console.WriteLine($"skip  {name} ({ex.Message})");
            }
            catch (Exception ex)
            {
                failed++;
                Console.WriteLine($"FAIL  {name}\n      {(ex is CheckFailed ? ex.Message : ex)}");
            }
        }
        int passed = tests.Length - failed - skipped;
        Console.WriteLine($"\n{passed} passed, {skipped} skipped, {failed} failed");
        return failed == 0 && passed > 0 ? 0 : 1;
    }
}
