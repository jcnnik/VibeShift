using System.Runtime.InteropServices;

namespace VibranceGui.Agent;

/// <param name="Text">Null for a separator.</param>
internal readonly record struct MenuEntry(uint Id, string? Text, bool Enabled = true, bool Checked = false, bool Default = false);

/// <summary>The icon next to the clock and its menu.</summary>
internal sealed unsafe class TrayIcon : IDisposable
{
    public const uint CallbackMessage = 0x8000 + 1;

    private readonly nint _window;
    private readonly nint _icon;
    private string? _shown;

    public TrayIcon(nint window)
    {
        _window = window;
        // 32512 is the number the compiler gives to the icon of the program.
        nint module = Native.GetModuleHandleW(0);
        int size = Native.GetSystemMetrics(Native.SmallIconWidth);
        _icon = Native.LoadImageW(module, 32512, Native.ImageIcon, size, size, 0);
        if (_icon == 0) _icon = Native.LoadImageW(0, 32512, Native.ImageIcon, 0, 0, Native.Shared);
    }

    /// <param name="again">The taskbar is new and does not know the icon.</param>
    public void Show(string text, bool again = false)
    {
        if (!again && text == _shown) return;
        bool add = again || _shown is null;
        var data = NewData();
        data.Flags = Native.NifMessage | Native.NifIcon | Native.NifTip | Native.NifShowTip;
        data.CallbackMessage = CallbackMessage;
        data.Icon = _icon;
        string tip = "vibranceGUI\n" + text;
        tip.AsSpan(0, Math.Min(tip.Length, 127)).CopyTo(new Span<char>(data.Tip, 128));
        // During the logon there may be no taskbar yet. It announces itself later, and then this is called again.
        if (Native.Shell_NotifyIconW(add ? Native.NimAdd : Native.NimModify, &data) == 0) return;
        _shown = text;
        if (!add) return;
        data.Version = 4;
        Native.Shell_NotifyIconW(Native.NimSetVersion, &data);
    }

    /// <summary>Shows a menu and waits for the choice.</summary>
    /// <returns>The id of the chosen entry, or 0.</returns>
    public uint ChooseFromMenu(int x, int y, ReadOnlySpan<MenuEntry> entries)
    {
        nint menu = Native.CreatePopupMenu();
        if (menu == 0) return 0;
        try
        {
            foreach (var entry in entries)
            {
                uint flags = entry.Text is null ? Native.MfSeparator
                    : (entry.Enabled ? 0 : Native.MfGrayed) | (entry.Checked ? Native.MfChecked : 0);
                Native.AppendMenuW(menu, flags, entry.Id, entry.Text?.Replace("&", "&&"));
                if (entry.Default) Native.SetMenuDefaultItem(menu, entry.Id, 0);
            }
            // Without this the menu would stay open when the user clicks somewhere else.
            Native.SetForegroundWindow(_window);
            uint chosen = Native.TrackPopupMenuEx(menu, Native.TpmReturnCommand | Native.TpmRightButton | Native.TpmBottomAlign, x, y, _window, 0);
            Native.PostMessageW(_window, 0, 0, 0);
            return chosen;
        }
        finally
        {
            Native.DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        var data = NewData();
        Native.Shell_NotifyIconW(Native.NimDelete, &data);
    }

    private Native.NotifyIconData NewData()
    {
        Native.NotifyIconData data = default;
        data.Size = (uint)sizeof(Native.NotifyIconData);
        data.Window = _window;
        data.Id = 1;
        return data;
    }
}
