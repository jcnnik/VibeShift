using System.Windows.Media;
using System.Windows.Shapes;

namespace VibranceGui.App;

internal static class Symbols
{
    private static readonly Geometry Pause = Geometry.Parse("M4.5,2.5 V11.5 M9.5,2.5 V11.5").Frozen();
    private static readonly Geometry Resume = Geometry.Parse("M4.5,2.5 L11.5,7 L4.5,11.5 Z").Frozen();

    /// <summary>Two bars, or a triangle while paused.</summary>
    public static void ShowPause(Path symbol, bool paused)
    {
        symbol.Data = paused ? Resume : Pause;
        symbol.StrokeThickness = paused ? 1.4 : 2.4;
        symbol.Fill = paused ? symbol.Stroke : null;
    }
}
