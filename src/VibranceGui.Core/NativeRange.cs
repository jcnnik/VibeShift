using VibranceGui.Ipc;

namespace VibranceGui.Core;

/// <summary>
/// The range a display driver reports for digital vibrance. <see cref="Neutral"/> is the value at which the driver
/// does not change the picture.
/// </summary>
public readonly record struct NativeRange(int Min, int Neutral, int Max)
{
    public bool IsUsable => Max > Neutral && Neutral >= Min;

    /// <summary>50 percent is neutral and 100 percent is the driver maximum, as in the NVIDIA Control Panel.</summary>
    public int FromLevel(int level)
    {
        double share = (Level.Clamp(level) - Level.Min) / (double)(Level.Max - Level.Min);
        return Neutral + (int)Math.Round((Max - Neutral) * share, MidpointRounding.AwayFromZero);
    }

    /// <summary>Values below neutral (less colour than normal) are reported as 50 percent.</summary>
    public int ToLevel(int value)
    {
        if (!IsUsable || value <= Neutral) return Level.Min;
        double share = (value - Neutral) / (double)(Max - Neutral);
        return Level.Clamp(Level.Min + (int)Math.Round(share * (Level.Max - Level.Min), MidpointRounding.AwayFromZero));
    }
}
