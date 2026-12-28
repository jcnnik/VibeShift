namespace VibranceGui.Agent;

internal enum IconCall { Add, Modify, SetVersion }

/// <summary>
/// Keeps an icon in the taskbar. That takes some persistence: while the Explorer is busy after the logon, adding an icon
/// can time out, and then nobody knows whether the icon is there.
/// </summary>
/// <param name="call">Talks to the taskbar. Returns false if that failed.</param>
internal sealed class IconKeeper(Func<IconCall, string, bool> call)
{
    public static readonly TimeSpan Pause = TimeSpan.FromSeconds(5);

    /// <summary>Two minutes. After that, the next change of the text or a new taskbar is the next chance.</summary>
    private const int MostAttempts = 24;

    private string _text = "";
    private string? _shown;
    private int _attempts;

    /// <summary>The icon is there and reports clicks in the way the agent understands.</summary>
    private bool _present;

    /// <summary>Whether <see cref="Retry"/> should be called after a pause.</summary>
    public bool NeedsRetry => !_present && _attempts is > 0 and < MostAttempts;

    /// <param name="newTaskbar">The Explorer was restarted and does not know the icon.</param>
    public void Show(string text, bool newTaskbar = false)
    {
        _text = text;
        if (newTaskbar)
        {
            _present = false;
            _attempts = 0;
        }
        if (_present && text == _shown) return;
        if (_present && call(IconCall.Modify, text)) _shown = text;
        else Retry();
    }

    public void Retry()
    {
        _attempts++;
        // If adding fails, the icon may exist all the same, from an attempt that seemed to have timed out.
        _present = (call(IconCall.Add, _text) || call(IconCall.Modify, _text)) && call(IconCall.SetVersion, _text);
        if (!_present) return;
        _shown = _text;
        _attempts = 0;
    }
}
