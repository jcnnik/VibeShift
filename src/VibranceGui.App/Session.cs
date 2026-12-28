using System.IO;
using System.Windows.Threading;
using VibranceGui.Ipc;

namespace VibranceGui.App;

/// <summary>
/// What the window and the tray card have in common: the last state of the agent, the selected game and the level that
/// is being changed right now.
/// </summary>
internal sealed class Session : IDisposable
{
    private readonly DispatcherTimer _settling;
    private readonly Func<bool> _dragging;
    private IAgentLink? _link;
    private int? _unsent;
    private bool _sending;

    /// <param name="dragging">Whether the user still holds the slider.</param>
    public Session(Func<bool> dragging)
    {
        _dragging = dragging;
        _settling = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _settling.Tick += (_, _) => Settle();
    }

    public AgentState? State { get; private set; }

    /// <summary>Id of the profile on display, or null for the desktop.</summary>
    public string? SelectedId { get; private set; }

    public Profile? Selected => State?.Profiles.FirstOrDefault(p => p.Id == SelectedId);

    /// <summary>What the user just set. Counts more than the agent's state until the changes have settled.</summary>
    private int? Edited { get; set; }

    public int Level => Edited ?? Selected?.Level ?? State?.DesktopLevel ?? Ipc.Level.Min;

    /// <summary>The desktop is selected, and the agent leaves it alone.</summary>
    public bool DesktopUntouched => Selected is null && State?.DesktopLevel is null && Edited is null;

    /// <summary>Anything may be different.</summary>
    public event Action? Changed;

    /// <summary>Only the level is different. Raised on every step of the slider.</summary>
    public event Action? LevelChanged;

    public event Action? ShowRequested;

    /// <summary>The agent refused something and says why.</summary>
    public event Action<string>? Refused;

    /// <summary>The connection is over. True if the agent ended as planned.</summary>
    public event Action<bool>? Disconnected;

    /// <summary>Called with every level before it is sent.</summary>
    public Func<int, Task>? BeforeLevel { get; set; }

    public void Attach(IAgentLink link, AgentState state, string? select)
    {
        Detach();
        // What was changed without a connection belongs to the old selection, which may not be the new one.
        _settling.Stop();
        _unsent = Edited = null;
        _link = link;
        link.StateChanged += Accept;
        link.ShowRequested += () => ShowRequested?.Invoke();
        link.Disconnected += planned => Disconnected?.Invoke(planned);
        SelectedId = select;
        Accept(state);
    }

    /// <summary>Otherwise the agent would still count this window and call it the other one.</summary>
    public void Detach()
    {
        _link?.Dispose();
        _link = null;
    }

    public void Dispose()
    {
        _settling.Stop();
        Detach();
    }

    private void Accept(AgentState state)
    {
        State = state;
        if (SelectedId is not null && Selected is null) SelectedId = state.Profiles.IsEmpty ? null : state.Profiles[0].Id;
        Changed?.Invoke();
    }

    /// <summary>Sends one change. Problems are reported with events, never with an exception.</summary>
    public async Task<bool> SendAsync(Func<IAgentLink, Task<AgentState>> change)
    {
        if (_link is not { } link)
        {
            Disconnected?.Invoke(false);
            return false;
        }
        try
        {
            Accept(await change(link));
            return true;
        }
        catch (AgentException ex)
        {
            Changed?.Invoke();
            Refused?.Invoke(ex.Message);
        }
        catch (IOException)
        {
            // Said here as well: an agent that hangs does not close the connection.
            if (_link == link) Disconnected?.Invoke(false);
        }
        return false;
    }

    public async Task QuitAgentAsync()
    {
        try
        {
            if (_link is { } link) await link.QuitAsync();
        }
        catch (Exception ex) when (ex is IOException or AgentException)
        {
            // It is gone already, which is what the user wanted.
        }
    }

    /// <returns>False if it was selected already.</returns>
    public bool Select(string? profileId)
    {
        if (SelectedId == profileId) return false;
        Flush();
        SelectedId = profileId;
        Changed?.Invoke();
        return true;
    }

    public async Task SetLevelAsync(int level)
    {
        Edited = _unsent = level;
        _settling.Stop();
        _settling.Start();
        LevelChanged?.Invoke();

        // While one is on its way, the ones in between are dropped, so a fast drag cannot queue up work.
        if (_sending) return;
        _sending = true;
        try
        {
            while (_unsent is int next && _link is not null)
            {
                _unsent = null;
                string? profile = SelectedId;
                if (BeforeLevel is { } before) await before(next);
                if (!await SendAsync(l => Send(l, profile, next))) break;
            }
        }
        finally
        {
            _sending = false;
        }
    }

    /// <summary>
    /// Before something else gets selected or the list is saved: the last level still belongs to the old selection, and
    /// the list must contain it even if the agent has not answered yet.
    /// </summary>
    public void Flush()
    {
        if (Edited is int edited && State is { } state)
        {
            State = Selected is { } current
                ? state with { Profiles = state.Profiles.Replace(current, current with { Level = edited }) }
                : state with { DesktopLevel = edited };
        }
        if (_unsent is int level && _link is not null)
        {
            string? profile = SelectedId;
            _ = SendAsync(l => Send(l, profile, level));
        }
        _unsent = Edited = null;
        _settling.Stop();
    }

    private static Task<AgentState> Send(IAgentLink link, string? profile, int level) =>
        profile is null ? link.SetDesktopLevelAsync(level) : link.SetProfileLevelAsync(profile, level);

    private void Settle()
    {
        if (_dragging() || _sending) return; // Ticks again.
        _settling.Stop();
        _unsent = Edited = null;
        LevelChanged?.Invoke();
    }
}
